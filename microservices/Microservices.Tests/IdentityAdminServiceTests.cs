using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microservices.Identity;
using Microservices.IdentityAdminService;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Microservices.Tests;

public sealed class IdentityAdminServiceTests
{
    [Fact]
    public async Task Admin_token_is_cached_and_user_search_uses_encoded_query()
    {
        var tokenRequests = 0;
        var roleRequests = 0;
        string? userQuery = null;
        var client = CreateKeycloakClient(new StubHttpMessageHandler((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/protocol/openid-connect/token", StringComparison.Ordinal))
            {
                tokenRequests++;
                return Json(HttpStatusCode.OK, "{\"access_token\":\"admin-token\",\"expires_in\":300}");
            }

            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            Assert.Equal("admin-token", request.Headers.Authorization?.Parameter);
            if (request.RequestUri.AbsolutePath.EndsWith("/users", StringComparison.Ordinal))
            {
                userQuery ??= request.RequestUri.Query;
                return Json(HttpStatusCode.OK, "[{\"id\":\"user-1\",\"username\":\"alice\",\"email\":\"alice@example.test\",\"enabled\":true}]");
            }

            if (request.RequestUri.AbsolutePath.EndsWith("/role-mappings/realm", StringComparison.Ordinal))
            {
                roleRequests++;
                return Json(HttpStatusCode.OK, "[{\"id\":\"role-1\",\"name\":\"catalog-reader\"}]");
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));

        var first = await client.SearchUsersAsync("alice +test", 0, 20, CancellationToken.None);
        var second = await client.SearchUsersAsync(null, 20, 20, CancellationToken.None);

        Assert.Equal(1, tokenRequests);
        Assert.Equal(0, roleRequests);
        Assert.Contains("search=alice%20%2Btest", userQuery, StringComparison.Ordinal);
        Assert.Equal("alice", first[0].Username);
        Assert.Null(first[0].Roles);
        Assert.Single(second);
    }

    [Fact]
    public async Task User_creation_never_sends_or_returns_a_plaintext_password()
    {
        string? requestBody = null;
        var client = CreateKeycloakClient(new StubHttpMessageHandler(async (request, cancellationToken) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/protocol/openid-connect/token", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, "{\"access_token\":\"admin-token\",\"expires_in\":300}");
            if (request.Method == HttpMethod.Post && request.RequestUri.AbsolutePath.EndsWith("/users", StringComparison.Ordinal))
            {
                requestBody = await request.Content!.ReadAsStringAsync(cancellationToken);
                var response = new HttpResponseMessage(HttpStatusCode.Created);
                response.Headers.Location = new Uri("https://keycloak.test/admin/realms/cleanarchitecture/users/user-1");
                return response;
            }
            if (request.Method == HttpMethod.Get && request.RequestUri.AbsolutePath.EndsWith("/users/user-1", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, "{\"id\":\"user-1\",\"username\":\"new-user\",\"email\":\"new@example.test\",\"enabled\":true}");
            if (request.Method == HttpMethod.Get && request.RequestUri.AbsolutePath.EndsWith("/role-mappings/realm", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, "[]");
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));

        var user = await client.CreateUserAsync(
            new CreateIdentityUserRequest("new-user", "new@example.test", null, null, []), CancellationToken.None);

        Assert.Equal("user-1", user.Id);
        Assert.Contains("UPDATE_PASSWORD", requestBody, StringComparison.Ordinal);
        Assert.DoesNotContain("\"password\"", requestBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"credentials\"", requestBody, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Public_client_uses_pkce_and_disables_direct_grants()
    {
        string? clientBody = null;
        var client = CreateKeycloakClient(new StubHttpMessageHandler(async (request, cancellationToken) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/protocol/openid-connect/token", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, "{\"access_token\":\"admin-token\",\"expires_in\":300}");
            if (request.Method == HttpMethod.Post && request.RequestUri.AbsolutePath.EndsWith("/clients", StringComparison.Ordinal))
            {
                clientBody = await request.Content!.ReadAsStringAsync(cancellationToken);
                return new HttpResponseMessage(HttpStatusCode.Created);
            }
            if (request.Method == HttpMethod.Get && request.RequestUri.Query.Contains("clientId=browser-app", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, "[{\"id\":\"client-1\",\"clientId\":\"browser-app\",\"publicClient\":true,\"serviceAccountsEnabled\":false}]");
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));

        var result = await client.CreatePublicPkceClientAsync(
            "browser-app", ["https://app.example.test/callback"], CancellationToken.None);

        Assert.True(result.PublicClient);
        Assert.Contains("pkce.code.challenge.method", clientBody, StringComparison.Ordinal);
        Assert.Contains("S256", clientBody, StringComparison.Ordinal);
        Assert.Contains("\"directAccessGrantsEnabled\":false", clientBody, StringComparison.Ordinal);
        Assert.DoesNotContain("*", clientBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Authorization_resource_update_serializes_scope_reference_property_names_as_lowercase()
    {
        string? updateBody = null;
        var client = CreateKeycloakClient(new StubHttpMessageHandler(async (request, cancellationToken) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/protocol/openid-connect/token", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, "{\"access_token\":\"admin-token\",\"expires_in\":300}");
            if (request.Method == HttpMethod.Get && request.RequestUri.Query.Contains("clientId=cleanarchitecture-api", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, "[{\"id\":\"api-client\",\"clientId\":\"cleanarchitecture-api\"}]");
            if (request.Method == HttpMethod.Get && path.EndsWith("/resource/resource-1", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, "{\"_id\":\"resource-1\",\"name\":\"catalog/products\",\"scopes\":[]}");
            if (request.Method == HttpMethod.Get && path.EndsWith("/scope", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, "[{\"id\":\"scope-1\",\"name\":\"read\"}]");
            if (request.Method == HttpMethod.Put && path.EndsWith("/resource/resource-1", StringComparison.Ordinal))
            {
                updateBody = await request.Content!.ReadAsStringAsync(cancellationToken);
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));

        await client.UpdateAuthorizationResourceAsync("resource-1",
            new CreateAuthorizationResourceRequest("catalog/products", "Catalog products", "catalog", ["/api/catalog/products"], ["read"]),
            CancellationToken.None);

        using var document = JsonDocument.Parse(updateBody!);
        var scope = Assert.Single(document.RootElement.GetProperty("scopes").EnumerateArray());
        Assert.Equal("scope-1", scope.GetProperty("id").GetString());
        Assert.Equal("read", scope.GetProperty("name").GetString());
        Assert.False(scope.TryGetProperty("Id", out _));
        Assert.False(scope.TryGetProperty("Name", out _));
    }

    [Fact]
    public async Task Administrative_roles_cannot_be_assigned_to_a_user()
    {
        var client = CreateKeycloakClient(new StubHttpMessageHandler((_, _) => Task.FromException<HttpResponseMessage>(
            new Xunit.Sdk.XunitException("Unexpected Keycloak request."))));

        await Assert.ThrowsAsync<ArgumentException>(() => client.SetAssignableRealmRolesAsync(
            "user-1", ["identity.users.write"], CancellationToken.None));
    }

    [Fact]
    public async Task Confidential_client_creation_fails_closed_without_a_secret_store()
    {
        var keycloak = CreateKeycloakClient(new StubHttpMessageHandler((_, _) => Task.FromException<HttpResponseMessage>(
            new Xunit.Sdk.XunitException("Keycloak must not be called."))));
        var provisioning = new ClientProvisioningService(keycloak, new UnconfiguredClientSecretStore());

        await Assert.ThrowsAsync<ClientSecretStoreUnavailableException>(() => provisioning.CreateAsync(
            new CreateIdentityClientRequest("service-app", IdentityClientTemplate.ConfidentialService, []), CancellationToken.None));
    }

    [Fact]
    public async Task Failed_secret_storage_deletes_the_confidential_client()
    {
        var deleteRequested = false;
        var client = CreateKeycloakClient(new StubHttpMessageHandler((request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/protocol/openid-connect/token", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, "{\"access_token\":\"admin-token\",\"expires_in\":300}");
            if (request.Method == HttpMethod.Post && path.EndsWith("/clients", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.Created);
            if (request.Method == HttpMethod.Get && request.RequestUri.Query.Contains("clientId=service-app", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, "[{\"id\":\"client-1\",\"clientId\":\"service-app\",\"publicClient\":false,\"serviceAccountsEnabled\":true}]");
            if (request.Method == HttpMethod.Get && path.EndsWith("/clients/client-1/client-secret", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, "{\"value\":\"never-log-or-return-this-secret\"}");
            if (request.Method == HttpMethod.Delete && path.EndsWith("/clients/client-1", StringComparison.Ordinal))
            {
                deleteRequested = true;
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));
        var provisioning = new ClientProvisioningService(client, new FailingClientSecretStore());

        await Assert.ThrowsAsync<ClientSecretStoreUnavailableException>(() => provisioning.CreateAsync(
            new CreateIdentityClientRequest("service-app", IdentityClientTemplate.ConfidentialService, []), CancellationToken.None));

        Assert.True(deleteRequested);
    }

    private static KeycloakAdminClient CreateKeycloakClient(HttpMessageHandler handler)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Keycloak:Realm"] = "cleanarchitecture",
            ["Keycloak:ProvisionerClientId"] = "cleanarchitecture-provisioner",
            ["Keycloak:ProvisionerClientSecret"] = "test-only-secret",
            ["Keycloak:AuthorizationClientId"] = "cleanarchitecture-api"
        }).Build();
        return new KeycloakAdminClient(new HttpClient(handler) { BaseAddress = new Uri("https://keycloak.test/") }, configuration);
    }

    private static HttpResponseMessage Json(HttpStatusCode statusCode, string json) => new(statusCode)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        public StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, HttpResponseMessage> send)
            : this((request, cancellationToken) => Task.FromResult(send(request, cancellationToken)))
        {
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }

    private sealed class FailingClientSecretStore : IClientSecretStore
    {
        public bool IsConfigured => true;

        public string GetReference(string clientId) => $"test-secret:{clientId}";

        public Task StoreAsync(string name, string secret, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Test secret store failure.");
    }
}

public sealed class KeycloakRoleClaimsTests
{
    [Fact]
    public void Realm_role_check_reads_Keycloak_realm_access_claim_and_fails_closed()
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim("realm_access", "{\"roles\":[\"identity.users.read\",\"catalog-reader\"]}")
        ], "Bearer"));

        Assert.True(KeycloakRoleClaims.HasRealmRole(principal, "identity.users.read"));
        Assert.False(KeycloakRoleClaims.HasRealmRole(principal, "identity.users.write"));

        var malformed = new ClaimsPrincipal(new ClaimsIdentity([new Claim("realm_access", "not-json")], "Bearer"));
        Assert.False(KeycloakRoleClaims.HasRealmRole(malformed, "identity.users.read"));
        Assert.False(KeycloakRoleClaims.HasRealmRole(new ClaimsPrincipal(), "identity.users.read"));
    }
}