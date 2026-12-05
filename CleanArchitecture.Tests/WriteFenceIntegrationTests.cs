using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Xunit;

namespace CleanArchitecture.Tests;

public sealed class WriteFenceIntegrationTests
{
    [Fact]
    public async Task Standby_region_rejects_mutations_and_is_not_ready()
    {
        await using var factory = new StandbyApiFactory();
        using var client = factory.CreateClient();

        var writeResponse = await client.PostAsJsonAsync("/api/orders", new { customerId = Guid.NewGuid(), items = Array.Empty<object>() });
        var readinessResponse = await client.GetAsync("/health/ready");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, writeResponse.StatusCode);
        Assert.True(readinessResponse.StatusCode == HttpStatusCode.ServiceUnavailable,
            $"Standby readiness failed: {await readinessResponse.Content.ReadAsStringAsync()}");
    }

    private sealed class StandbyApiFactory : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureLogging(logging => logging.SetMinimumLevel(LogLevel.Error).AddConsole());
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["ConnectionStrings:DefaultConnection"] = "Server=localhost;Database=DoNotConnect;User Id=unused;Password=unused;TrustServerCertificate=True",
                    ["Database:Provider"] = "SqlServer",
                    ["Availability:WriteEnabled"] = "false",
                    ["Authentication:Authority"] = "https://issuer.example.test",
                    ["Authentication:MetadataAddress"] = "",
                    ["Authentication:Audience"] = "cleanarchitecture-tests",
                    ["Authentication:ClientId"] = "cleanarchitecture-tests",
                    ["Authentication:AllowInsecureMetadata"] = "false"
                }));
        }
    }
}