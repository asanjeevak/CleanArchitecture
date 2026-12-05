using System.Net;
using System.Security.Claims;
using System.Text;
using Microservices.CatalogService;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Microservices.Tests;

public sealed class CatalogAuthorizationTests
{
    [Fact]
    public void TokenPermissions_RequiresExactResourceAndScope()
    {
        var user = Principal("""
            {"permissions":[{"rsname":"catalog/products","scopes":["read"]}]}
            """);

        Assert.True(CatalogPermissionClaimReader.HasPermission(user, "catalog/products", "read"));
        Assert.False(CatalogPermissionClaimReader.HasPermission(user, "catalog/products", "update"));
        Assert.False(CatalogPermissionClaimReader.HasPermission(user, "catalog/other", "read"));
    }

    [Fact]
    public void TokenPermissions_RejectsMalformedOrUnexpectedClaims()
    {
        var malformed = Principal("not-json");
        var wrongShape = Principal("""{"permissions":[{"scopes":["read"]}]}""");

        Assert.False(CatalogPermissionClaimReader.HasPermission(malformed, "catalog/products", "read"));
        Assert.False(CatalogPermissionClaimReader.HasPermission(wrongShape, "catalog/products", "read"));
    }

    [Fact]
    public async Task TokenPermissions_StrategyAllowsOnlyTheExactResourceAndScope()
    {
        var evaluator = new TokenPermissionAuthorizationEvaluator();
        var caller = Principal("""{"permissions":[{"rsname":"catalog/products","scopes":["read"]}]}""");

        Assert.True(await evaluator.IsAllowedAsync(caller, null, "catalog/products", "read", CancellationToken.None));
        Assert.False(await evaluator.IsAllowedAsync(caller, null, "catalog/products", "update", CancellationToken.None));
        Assert.False(await evaluator.IsAllowedAsync(caller, null, "catalog/other", "read", CancellationToken.None));
    }

    [Fact]
    public async Task RemoteDecision_StrategyDeniesWhenCallerTokenIsMissing()
    {
        using var httpClient = new HttpClient(new StubHttpMessageHandler((_, _) =>
            Task.FromResult(JsonResponse("""{"result":true}"""))));
        var evaluator = new RemoteDecisionAuthorizationEvaluator(CreateRemoteClient(httpClient));

        Assert.False(await evaluator.IsAllowedAsync(Principal("{}"), null,
            "catalog/products", "read", CancellationToken.None));
    }

    [Fact]
    public async Task RemoteDecision_SendsCallerTokenAndExplicitPermission()
    {
        string? authorization = null;
        string? form = null;
        using var httpClient = new HttpClient(new StubHttpMessageHandler(async (request, cancellationToken) =>
        {
            authorization = request.Headers.Authorization?.ToString();
            form = await request.Content!.ReadAsStringAsync(cancellationToken);
            return JsonResponse("""{"result":true}""");
        }));
        var decisionClient = CreateRemoteClient(httpClient);

        var allowed = await decisionClient.IsAllowedAsync("caller-access-token", "catalog/products", "update", CancellationToken.None);

        Assert.True(allowed);
        Assert.Equal("Bearer caller-access-token", authorization);
        Assert.Contains("grant_type=urn%3Aietf%3Aparams%3Aoauth%3Agrant-type%3Auma-ticket", form);
        Assert.Contains("audience=cleanarchitecture-api", form);
        Assert.Contains("permission=catalog%2Fproducts%23update", form);
        Assert.Contains("response_mode=decision", form);
    }

    [Fact]
    public async Task RemoteDecision_DeniesExplicitDenialAndProviderErrors()
    {
        using var deniedClient = new HttpClient(new StubHttpMessageHandler((_, _) => Task.FromResult(JsonResponse("""{"result":false}"""))));
        using var unavailableClient = new HttpClient(new StubHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable))));

        Assert.False(await CreateRemoteClient(deniedClient).IsAllowedAsync("token", "catalog/products", "read", CancellationToken.None));
        Assert.False(await CreateRemoteClient(unavailableClient).IsAllowedAsync("token", "catalog/products", "read", CancellationToken.None));
    }

    [Fact]
    public async Task RemoteDecision_DeniesTimeout()
    {
        using var httpClient = new HttpClient(new StubHttpMessageHandler((_, _) => throw new TaskCanceledException("provider timeout")));

        Assert.False(await CreateRemoteClient(httpClient).IsAllowedAsync("token", "catalog/products", "read", CancellationToken.None));
    }

    private static ClaimsPrincipal Principal(string authorizationClaim) =>
        new(new ClaimsIdentity([new Claim("authorization", authorizationClaim)], "test"));

    private static RemoteAuthorizationDecisionClient CreateRemoteClient(HttpClient httpClient) =>
        new(httpClient,
            new CatalogAuthorizationSettings(
                "http://localhost:8280/realms/cleanarchitecture/protocol/openid-connect/token", "cleanarchitecture-api", 64),
            NullLogger<RemoteAuthorizationDecisionClient>.Instance);

    private static HttpResponseMessage JsonResponse(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    private sealed class StubHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }
}