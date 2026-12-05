using System.Net;
using System.Net.Http.Json;
using System.Text.Encodings.Web;
using System.Security.Claims;
using CleanArchitecture.Api.Contracts;
using CleanArchitecture.Infrastructure.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.TestHost;
using Xunit;

namespace CleanArchitecture.Tests;

public sealed class OrderApiIntegrationTests
{
    [DatabaseFact]
    public async Task Checkout_is_atomic_and_cancellation_restores_inventory()
    {
        var provider = Environment.GetEnvironmentVariable("DATABASE_PROVIDER")!;
        var sourceConnectionString = Environment.GetEnvironmentVariable("DATABASE_TEST_CONNECTION")!;
        var databaseName = $"cleanarch_test_{Guid.NewGuid():N}";
        var (adminConnectionString, databaseConnectionString) = provider switch
        {
            "SqlServer" => (
                new SqlConnectionStringBuilder(sourceConnectionString) { InitialCatalog = "master" }.ConnectionString,
                new SqlConnectionStringBuilder(sourceConnectionString) { InitialCatalog = databaseName }.ConnectionString),
            "PostgreSql" => (
                new Npgsql.NpgsqlConnectionStringBuilder(sourceConnectionString) { Database = "postgres" }.ConnectionString,
                new Npgsql.NpgsqlConnectionStringBuilder(sourceConnectionString) { Database = databaseName }.ConnectionString),
            _ => throw new InvalidOperationException("DATABASE_PROVIDER must be SqlServer or PostgreSql.")
        };

        await using (var adminConnection = CreateConnection(provider, adminConnectionString))
        {
            await adminConnection.OpenAsync();
            await using var createDatabase = adminConnection.CreateCommand();
            createDatabase.CommandText = provider == "SqlServer"
                ? $"CREATE DATABASE [{databaseName}]"
                : $"CREATE DATABASE \"{databaseName}\"";
            await createDatabase.ExecuteNonQueryAsync();
        }

        try
        {
            await using var factory = new TestApiFactory(databaseConnectionString, provider);
            await factory.MigrateDatabaseAsync();
            using var client = factory.CreateClient();

            var customerResponse = await client.PostAsJsonAsync("/api/customers",
                new CustomerRequest("Ada Lovelace", $"ada-{Guid.NewGuid():N}@example.com", "+1 555 0100"));
            Assert.True(customerResponse.StatusCode == HttpStatusCode.Created,
                $"Customer create failed: {await customerResponse.Content.ReadAsStringAsync()}");
            var customer = await customerResponse.Content.ReadFromJsonAsync<CustomerResponse>();
            Assert.NotNull(customer);

            var productResponse = await client.PostAsJsonAsync("/api/products",
                new ProductRequest($"KB-{Guid.NewGuid():N}", "Keyboard", 12.50m, 3, "EUR"));
            Assert.Equal(HttpStatusCode.Created, productResponse.StatusCode);
            var product = await productResponse.Content.ReadFromJsonAsync<ProductResponse>();
            Assert.NotNull(product);
            Assert.Equal("EUR", product.CurrencyCode);

            var orderRequest = new OrderRequest(customer.Id, [new OrderItemRequest(product.Id, 2)]);
            var checkoutResponses = await Task.WhenAll(
                client.PostAsJsonAsync("/api/orders", orderRequest),
                client.PostAsJsonAsync("/api/orders", orderRequest));

            var placedResponse = Assert.Single(checkoutResponses, response => response.StatusCode == HttpStatusCode.Created);
            Assert.Single(checkoutResponses, response => response.StatusCode == HttpStatusCode.Conflict);
            var order = await placedResponse.Content.ReadFromJsonAsync<OrderResponse>();
            Assert.NotNull(order);
            Assert.Equal(25.00m, order.Total);
            Assert.Equal("EUR", order.CurrencyCode);
            Assert.Equal("Keyboard", Assert.Single(order.Items).ProductName);

            var inventoryResponse = await client.GetAsync($"/api/products/{product.Id}");
            var inventory = await inventoryResponse.Content.ReadFromJsonAsync<ProductResponse>();
            Assert.Equal(1, inventory!.AvailableQuantity);

            var cancelResponse = await client.PostAsync($"/api/orders/{order.Id}/cancel", content: null);
            Assert.Equal(HttpStatusCode.NoContent, cancelResponse.StatusCode);
            var repeatedCancel = await client.PostAsync($"/api/orders/{order.Id}/cancel", content: null);
            Assert.Equal(HttpStatusCode.Conflict, repeatedCancel.StatusCode);

            var restoredInventoryResponse = await client.GetAsync($"/api/products/{product.Id}");
            var restoredInventory = await restoredInventoryResponse.Content.ReadFromJsonAsync<ProductResponse>();
            Assert.Equal(3, restoredInventory!.AvailableQuantity);
        }
        finally
        {
            SqlConnection.ClearAllPools();
            Npgsql.NpgsqlConnection.ClearAllPools();
            await using var adminConnection = CreateConnection(provider, adminConnectionString);
            await adminConnection.OpenAsync();
            await using var dropDatabase = adminConnection.CreateCommand();
            dropDatabase.CommandText = provider == "SqlServer"
                ? $"ALTER DATABASE [{databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{databaseName}]"
                : $"DROP DATABASE \"{databaseName}\"";
            await dropDatabase.ExecuteNonQueryAsync();
        }
    }

    private static System.Data.Common.DbConnection CreateConnection(string provider, string connectionString) =>
        provider switch
        {
            "SqlServer" => new SqlConnection(connectionString),
            "PostgreSql" => new Npgsql.NpgsqlConnection(connectionString),
            _ => throw new InvalidOperationException("DATABASE_PROVIDER must be SqlServer or PostgreSql.")
        };

    private sealed class TestApiFactory(string connectionString, string provider) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureLogging(logging => logging.SetMinimumLevel(LogLevel.Error).AddConsole());
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["ConnectionStrings:DefaultConnection"] = connectionString,
                    ["Database:Provider"] = Environment.GetEnvironmentVariable("DATABASE_PROVIDER"),
                    ["Authentication:Authority"] = "https://issuer.example.test",
                    ["Authentication:Audience"] = "cleanarchitecture-tests"
                }));
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IDbContextOptionsConfiguration<AppDbContext>>();
                services.RemoveAll<DbContextOptions<AppDbContext>>();
                services.RemoveAll<AppDbContext>();
                services.AddDbContext<AppDbContext>(options =>
                {
                    if (provider == "SqlServer")
                    {
                        options.UseSqlServer(connectionString);
                    }
                    else
                    {
                        options.UseNpgsql(connectionString, postgres =>
                            postgres.MigrationsAssembly("CleanArchitecture.Infrastructure.PostgreSql"));
                    }
                });
                services.AddAuthentication(options =>
                {
                    options.DefaultAuthenticateScheme = TestAuthHandler.SchemeName;
                    options.DefaultChallengeScheme = TestAuthHandler.SchemeName;
                    options.DefaultScheme = TestAuthHandler.SchemeName;
                }).AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { });
            });
        }

        public async Task MigrateDatabaseAsync()
        {
            await using var scope = Services.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<AppDbContext>().Database;
            var configuredDatabase = database.GetDbConnection().Database;
            Assert.StartsWith("cleanarch_test_", configuredDatabase, StringComparison.Ordinal);
            await database.MigrateAsync();
        }
    }

}

public sealed class DatabaseFactAttribute : FactAttribute
{
    public DatabaseFactAttribute()
    {
        if (!string.Equals(Environment.GetEnvironmentVariable("RUN_DATABASE_INTEGRATION_TESTS"), "true", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DATABASE_PROVIDER")) ||
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DATABASE_TEST_CONNECTION")))
        {
            Skip = "Set RUN_DATABASE_INTEGRATION_TESTS=true, DATABASE_PROVIDER, and DATABASE_TEST_CONNECTION for disposable database integration tests.";
        }
    }
}

public sealed class TestAuthHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "IntegrationTest";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var identity = new ClaimsIdentity(
            [new Claim("sub", "integration-test"), new Claim("scope", "customers.read customers.write catalog.read catalog.write orders.read orders.write")],
            SchemeName);
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName);
        return Task.FromResult(AuthenticateResult.Success(ticket));
    }
}