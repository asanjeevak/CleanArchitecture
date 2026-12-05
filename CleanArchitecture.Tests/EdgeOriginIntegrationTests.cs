using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace CleanArchitecture.Tests;

public sealed class EdgeOriginIntegrationTests
{
    [Fact]
    public async Task Origin_header_is_required_except_for_health_probes()
    {
        await using var factory = new EdgeProtectedApiFactory();
        Assert.True(factory.Services.GetRequiredService<IConfiguration>().GetValue<bool>("Edge:RequireOriginVerification"));
        using var client = factory.CreateClient();

        var blockedResponse = await client.GetAsync("/app-config.json");
        using var approvedRequest = new HttpRequestMessage(HttpMethod.Get, "/app-config.json");
        approvedRequest.Headers.Add("X-Origin-Verify", "test-origin-value");
        var approvedResponse = await client.SendAsync(approvedRequest);
        var healthResponse = await client.GetAsync("/health/live");

        Assert.Equal(HttpStatusCode.Forbidden, blockedResponse.StatusCode);
        Assert.True(approvedResponse.StatusCode == HttpStatusCode.OK,
            $"Origin-verified config request failed: {await approvedResponse.Content.ReadAsStringAsync()}");
        Assert.Equal(HttpStatusCode.OK, healthResponse.StatusCode);
    }

    private sealed class EdgeProtectedApiFactory : WebApplicationFactory<Program>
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
                    ["Edge:RequireOriginVerification"] = "true",
                    ["Edge:OriginVerifyValue"] = "test-origin-value",
                    ["Authentication:Authority"] = "https://issuer.example.test",
                    ["Authentication:MetadataAddress"] = "",
                    ["Authentication:Audience"] = "cleanarchitecture-tests",
                    ["Authentication:ClientId"] = "cleanarchitecture-tests",
                    ["Authentication:AllowInsecureMetadata"] = "false"
                }));
        }
    }
}