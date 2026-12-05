using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Microservices.IdentityAdminService;

public sealed class KeycloakAdminException(HttpStatusCode statusCode) : Exception("Keycloak Admin REST request failed.")
{
    public HttpStatusCode StatusCode { get; } = statusCode;
}

public sealed class KeycloakAdminClient
{
    private readonly HttpClient _httpClient;
    private readonly string _realm;
    private readonly string _provisionerClientId;
    private readonly string _provisionerClientSecret;
    private readonly string _authorizationClientId;
    private readonly SemaphoreSlim _tokenLock = new(1, 1);
    private string? _accessToken;
    private DateTimeOffset _accessTokenExpiresAt;

    public KeycloakAdminClient(HttpClient httpClient, IConfiguration configuration)
    {
        _httpClient = httpClient;
        _realm = configuration["Keycloak:Realm"] ?? throw new InvalidOperationException("Keycloak realm is required.");
        _provisionerClientId = configuration["Keycloak:ProvisionerClientId"] ?? throw new InvalidOperationException("Keycloak provisioner client ID is required.");
        _provisionerClientSecret = configuration["Keycloak:ProvisionerClientSecret"] ?? throw new InvalidOperationException("Keycloak provisioner secret is required.");
        _authorizationClientId = configuration["Keycloak:AuthorizationClientId"] ?? "cleanarchitecture-api";
    }

    public async Task CheckReadyAsync(CancellationToken cancellationToken)
    {
        using var response = await SendAdminAsync(HttpMethod.Get, "users?first=0&max=1", null, cancellationToken);
    }

    public async Task<IReadOnlyList<IdentityUser>> SearchUsersAsync(string? search, int first, int max, CancellationToken cancellationToken)
    {
        var query = $"users?first={first}&max={max}";
        if (!string.IsNullOrWhiteSpace(search)) query += $"&search={Uri.EscapeDataString(search)}";
        using var response = await SendAdminAsync(HttpMethod.Get, query, null, cancellationToken);
        var users = await response.Content.ReadFromJsonAsync<List<KeycloakUserRepresentation>>(cancellationToken: cancellationToken) ?? [];
        return users.Select(user => ToIdentityUser(user, null)).ToArray();
    }

    public async Task<IdentityUser> CreateUserAsync(CreateIdentityUserRequest request, CancellationToken cancellationToken)
    {
        var representation = new KeycloakUserRepresentation
        {
            Username = request.Username,
            Email = request.Email,
            FirstName = request.FirstName,
            LastName = request.LastName,
            Enabled = true,
            EmailVerified = false,
            RequiredActions = ["UPDATE_PASSWORD"]
        };
        using var response = await SendAdminAsync(HttpMethod.Post, "users", representation, cancellationToken);
        var id = response.Headers.Location?.Segments.LastOrDefault()?.Trim('/');
        if (string.IsNullOrWhiteSpace(id)) throw new KeycloakAdminException(HttpStatusCode.BadGateway);
        return await GetUserAsync(id, cancellationToken);
    }

    public async Task<IdentityUser> GetUserAsync(string userId, CancellationToken cancellationToken)
    {
        var user = await GetAsync<KeycloakUserRepresentation>($"users/{EscapePathSegment(userId)}", cancellationToken);
        var roles = await GetUserRealmRoleNamesAsync(user.Id, cancellationToken);
        return ToIdentityUser(user, roles);
    }

    public async Task UpdateUserAsync(string userId, UpdateIdentityUserRequest request, CancellationToken cancellationToken)
    {
        var path = $"users/{EscapePathSegment(userId)}";
        var user = await GetAsync<JsonObject>(path, cancellationToken);
        user["email"] = request.Email;
        user["firstName"] = request.FirstName;
        user["lastName"] = request.LastName;
        using var response = await SendAdminAsync(HttpMethod.Put, path, user, cancellationToken);
    }

    public async Task DisableUserAsync(string userId, CancellationToken cancellationToken)
    {
        var path = $"users/{EscapePathSegment(userId)}";
        var user = await GetAsync<JsonObject>(path, cancellationToken);
        user["enabled"] = false;
        using var response = await SendAdminAsync(HttpMethod.Put, path, user, cancellationToken);
    }

    public async Task SendPasswordSetupEmailAsync(string userId, CancellationToken cancellationToken)
    {
        using var response = await SendAdminAsync(HttpMethod.Put,
            $"users/{EscapePathSegment(userId)}/execute-actions-email", new[] { "UPDATE_PASSWORD" }, cancellationToken);
    }

    public async Task DeleteUserAsync(string userId, CancellationToken cancellationToken)
    {
        using var response = await SendAdminAsync(HttpMethod.Delete, $"users/{EscapePathSegment(userId)}", null, cancellationToken);
    }

    public async Task<IReadOnlyList<string>> GetUserRealmRoleNamesAsync(string userId, CancellationToken cancellationToken)
    {
        using var response = await SendAdminAsync(HttpMethod.Get, $"users/{EscapePathSegment(userId)}/role-mappings/realm", null, cancellationToken);
        var roles = await response.Content.ReadFromJsonAsync<List<KeycloakRoleRepresentation>>(cancellationToken: cancellationToken) ?? [];
        return roles.Select(role => role.Name).ToArray();
    }

    public async Task SetAssignableRealmRolesAsync(string userId, IReadOnlyCollection<string> roleNames, CancellationToken cancellationToken)
    {
        var requestedNames = roleNames.Distinct(StringComparer.Ordinal).ToArray();
        if (requestedNames.Any(name => !IsAssignableRole(name))) throw new ArgumentException("Administrative and built-in roles cannot be assigned through this API.");

        var availableRoles = await GetRealmRoleRepresentationsAsync(cancellationToken);
        var requestedRoles = requestedNames.Select(name =>
            availableRoles.SingleOrDefault(role => string.Equals(role.Name, name, StringComparison.Ordinal))
            ?? throw new KeycloakAdminException(HttpStatusCode.NotFound)).ToArray();
        var assignedRoles = await GetRealmRoleRepresentationsForUserAsync(userId, cancellationToken);
        var removals = assignedRoles.Where(role => IsAssignableRole(role.Name) && !requestedNames.Contains(role.Name, StringComparer.Ordinal)).ToArray();
        var additions = requestedRoles.Where(role => assignedRoles.All(assigned => assigned.Id != role.Id)).ToArray();

        if (removals.Length > 0)
        {
            using var response = await SendAdminAsync(HttpMethod.Delete, $"users/{EscapePathSegment(userId)}/role-mappings/realm", removals, cancellationToken);
        }
        if (additions.Length > 0)
        {
            using var response = await SendAdminAsync(HttpMethod.Post, $"users/{EscapePathSegment(userId)}/role-mappings/realm", additions, cancellationToken);
        }
    }

    public async Task<IReadOnlyList<IdentityRole>> GetRealmRolesAsync(CancellationToken cancellationToken)
    {
        var roles = await GetRealmRoleRepresentationsAsync(cancellationToken);
        return roles.Select(role => new IdentityRole(role.Id, role.Name, role.Description)).ToArray();
    }

    public async Task<IdentityRole> CreateRealmRoleAsync(CreateIdentityRoleRequest request, CancellationToken cancellationToken)
    {
        using (await SendAdminAsync(HttpMethod.Post, "roles", new { name = request.Name, description = request.Description }, cancellationToken)) { }
        var role = await GetAsync<KeycloakRoleRepresentation>($"roles/{EscapePathSegment(request.Name)}", cancellationToken);
        return new IdentityRole(role.Id, role.Name, role.Description);
    }

    public async Task UpdateRealmRoleAsync(string roleName, CreateIdentityRoleRequest request, CancellationToken cancellationToken)
    {
        var path = $"roles/{EscapePathSegment(roleName)}";
        var role = await GetAsync<JsonObject>(path, cancellationToken);
        role["description"] = request.Description;
        using var response = await SendAdminAsync(HttpMethod.Put, path, role, cancellationToken);
    }

    public async Task DeleteRealmRoleAsync(string roleName, CancellationToken cancellationToken)
    {
        using var response = await SendAdminAsync(HttpMethod.Delete, $"roles/{EscapePathSegment(roleName)}", null, cancellationToken);
    }

    public async Task<IReadOnlyList<IdentityClient>> GetClientsAsync(int first, int max, CancellationToken cancellationToken)
    {
        using var response = await SendAdminAsync(HttpMethod.Get, $"clients?first={first}&max={max}", null, cancellationToken);
        var clients = await response.Content.ReadFromJsonAsync<List<KeycloakClientRepresentation>>(cancellationToken: cancellationToken) ?? [];
        return clients.Select(ToIdentityClient).ToArray();
    }

    public async Task<IdentityClient> CreatePublicPkceClientAsync(string clientId, IReadOnlyList<string> redirectUris, CancellationToken cancellationToken)
    {
        var webOrigins = redirectUris.Select(uri => new Uri(uri).GetLeftPart(UriPartial.Authority)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var representation = new
        {
            clientId,
            name = clientId,
            enabled = true,
            protocol = "openid-connect",
            publicClient = true,
            standardFlowEnabled = true,
            directAccessGrantsEnabled = false,
            serviceAccountsEnabled = false,
            redirectUris,
            webOrigins,
            attributes = new Dictionary<string, string>
            {
                ["pkce.code.challenge.method"] = "S256"
            }
        };
        using var response = await SendAdminAsync(HttpMethod.Post, "clients", representation, cancellationToken);
        return await GetClientByClientIdAsync(clientId, cancellationToken);
    }

    public async Task<(IdentityClient Client, string Secret)> CreateConfidentialServiceClientAsync(string clientId, CancellationToken cancellationToken)
    {
        using (await SendAdminAsync(HttpMethod.Post, "clients", new
        {
            clientId,
            name = clientId,
            enabled = true,
            protocol = "openid-connect",
            publicClient = false,
            bearerOnly = false,
            standardFlowEnabled = false,
            directAccessGrantsEnabled = false,
            serviceAccountsEnabled = true,
            fullScopeAllowed = false
        }, cancellationToken)) { }

        try
        {
            var client = await GetClientByClientIdAsync(clientId, cancellationToken);
            var representation = await FindClientRepresentationAsync(clientId, cancellationToken);
            var secretResponse = await GetAsync<KeycloakClientSecretRepresentation>($"clients/{EscapePathSegment(representation.Id)}/client-secret", cancellationToken);
            if (string.IsNullOrWhiteSpace(secretResponse.Value)) throw new KeycloakAdminException(HttpStatusCode.BadGateway);
            return (client, secretResponse.Value);
        }
        catch
        {
            await DeleteClientAsync(clientId, CancellationToken.None);
            throw;
        }
    }

    public async Task DeleteClientAsync(string clientId, CancellationToken cancellationToken)
    {
        var client = await FindClientRepresentationAsync(clientId, cancellationToken);
        using var response = await SendAdminAsync(HttpMethod.Delete, $"clients/{EscapePathSegment(client.Id)}", null, cancellationToken);
    }

    public async Task<IReadOnlyList<AuthorizationResource>> GetAuthorizationResourcesAsync(CancellationToken cancellationToken)
    {
        using var response = await SendAdminAsync(HttpMethod.Get, await AuthorizationPathAsync("resource", cancellationToken), null, cancellationToken);
        var resources = await response.Content.ReadFromJsonAsync<List<KeycloakAuthorizationResourceRepresentation>>(cancellationToken: cancellationToken) ?? [];
        return resources.Select(resource => new AuthorizationResource(
            resource.Id, resource.Name, resource.DisplayName, resource.Type, resource.Uris, resource.Scopes)).ToArray();
    }

    public async Task<AuthorizationResource> CreateAuthorizationResourceAsync(CreateAuthorizationResourceRequest request, CancellationToken cancellationToken)
    {
        using var response = await SendAdminAsync(HttpMethod.Post, await AuthorizationPathAsync("resource", cancellationToken), new
        {
            name = request.Name,
            displayName = request.DisplayName,
            type = request.Type,
            uris = request.Uris,
            scopes = request.Scopes.Select(name => new { name }).ToArray()
        }, cancellationToken);
        return (await GetAuthorizationResourcesAsync(cancellationToken)).Single(resource => resource.Name == request.Name);
    }

    public async Task UpdateAuthorizationResourceAsync(string resourceId, CreateAuthorizationResourceRequest request, CancellationToken cancellationToken)
    {
        var path = await AuthorizationPathAsync("resource", cancellationToken);
        var resource = await GetAsync<JsonObject>($"{path}/{EscapePathSegment(resourceId)}", cancellationToken);
        var scopes = await GetAuthorizationScopesAsync(cancellationToken);
        var scopeReferences = request.Scopes.Select(name =>
        {
            var scope = scopes.SingleOrDefault(item => item.Name == name)
                ?? throw new KeycloakAdminException(HttpStatusCode.NotFound);
            return new AuthorizationScopeReference(scope.Id, scope.Name);
        }).ToArray();
        resource["name"] = request.Name;
        resource["displayName"] = request.DisplayName;
        resource["type"] = request.Type;
        resource["uris"] = JsonSerializer.SerializeToNode(request.Uris);
        resource["scopes"] = JsonSerializer.SerializeToNode(scopeReferences, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        using var response = await SendAdminAsync(HttpMethod.Put, $"{path}/{EscapePathSegment(resourceId)}", resource, cancellationToken);
    }

    public async Task DeleteAuthorizationResourceAsync(string resourceId, CancellationToken cancellationToken)
    {
        var path = await AuthorizationPathAsync("resource", cancellationToken);
        using var response = await SendAdminAsync(HttpMethod.Delete, $"{path}/{EscapePathSegment(resourceId)}", null, cancellationToken);
    }

    public async Task<IReadOnlyList<AuthorizationScope>> GetAuthorizationScopesAsync(CancellationToken cancellationToken)
    {
        using var response = await SendAdminAsync(HttpMethod.Get, await AuthorizationPathAsync("scope", cancellationToken), null, cancellationToken);
        return await response.Content.ReadFromJsonAsync<List<AuthorizationScope>>(cancellationToken: cancellationToken) ?? [];
    }

    public async Task CreateAuthorizationScopeAsync(CreateAuthorizationScopeRequest request, CancellationToken cancellationToken)
    {
        using var response = await SendAdminAsync(HttpMethod.Post, await AuthorizationPathAsync("scope", cancellationToken), new { name = request.Name }, cancellationToken);
    }

    public async Task UpdateAuthorizationScopeAsync(string scopeId, CreateAuthorizationScopeRequest request, CancellationToken cancellationToken)
    {
        var path = await AuthorizationPathAsync("scope", cancellationToken);
        using var response = await SendAdminAsync(HttpMethod.Put, $"{path}/{EscapePathSegment(scopeId)}", new { id = scopeId, name = request.Name }, cancellationToken);
    }

    public async Task DeleteAuthorizationScopeAsync(string scopeId, CancellationToken cancellationToken)
    {
        var path = await AuthorizationPathAsync("scope", cancellationToken);
        using var response = await SendAdminAsync(HttpMethod.Delete, $"{path}/{EscapePathSegment(scopeId)}", null, cancellationToken);
    }

    public async Task<IReadOnlyList<AuthorizationPolicy>> GetAuthorizationPoliciesAsync(CancellationToken cancellationToken)
    {
        using var response = await SendAdminAsync(HttpMethod.Get, await AuthorizationPathAsync("policy", cancellationToken), null, cancellationToken);
        return await response.Content.ReadFromJsonAsync<List<AuthorizationPolicy>>(cancellationToken: cancellationToken) ?? [];
    }

    public async Task CreateRolePolicyAsync(CreateAuthorizationRolePolicyRequest request, CancellationToken cancellationToken)
    {
        var role = await GetAsync<KeycloakRoleRepresentation>($"roles/{EscapePathSegment(request.RoleName)}", cancellationToken);
        using var response = await SendAdminAsync(HttpMethod.Post, await AuthorizationPathAsync("policy/role", cancellationToken), new
        {
            name = request.Name,
            type = "role",
            logic = "POSITIVE",
            decisionStrategy = "UNANIMOUS",
            roles = new[] { new { id = role.Id, required = true } }
        }, cancellationToken);
    }

    public async Task UpdateRolePolicyAsync(string policyId, CreateAuthorizationRolePolicyRequest request, CancellationToken cancellationToken)
    {
        var role = await GetAsync<KeycloakRoleRepresentation>($"roles/{EscapePathSegment(request.RoleName)}", cancellationToken);
        using var response = await SendAdminAsync(HttpMethod.Put,
            await AuthorizationPathAsync($"policy/role/{EscapePathSegment(policyId)}", cancellationToken), new
            {
                id = policyId,
                name = request.Name,
                type = "role",
                logic = "POSITIVE",
                decisionStrategy = "UNANIMOUS",
                roles = new[] { new { id = role.Id, required = true } }
            }, cancellationToken);
    }

    public async Task DeleteAuthorizationPolicyAsync(string policyId, CancellationToken cancellationToken)
    {
        using var response = await SendAdminAsync(HttpMethod.Delete,
            await AuthorizationPathAsync($"policy/{EscapePathSegment(policyId)}", cancellationToken), null, cancellationToken);
    }

    public async Task<IReadOnlyList<AuthorizationPermission>> GetAuthorizationPermissionsAsync(CancellationToken cancellationToken)
    {
        using var response = await SendAdminAsync(HttpMethod.Get, await AuthorizationPathAsync("permission", cancellationToken), null, cancellationToken);
        return await response.Content.ReadFromJsonAsync<List<AuthorizationPermission>>(cancellationToken: cancellationToken) ?? [];
    }

    public async Task CreateScopePermissionAsync(CreateAuthorizationPermissionRequest request, CancellationToken cancellationToken)
    {
        using var response = await SendAdminAsync(HttpMethod.Post, await AuthorizationPathAsync("permission/scope", cancellationToken), new
        {
            name = request.Name,
            type = "scope",
            logic = "POSITIVE",
            decisionStrategy = "UNANIMOUS",
            resources = new[] { request.ResourceId },
            scopes = new[] { request.ScopeName },
            policies = request.PolicyIds
        }, cancellationToken);
    }

    public async Task UpdateScopePermissionAsync(string permissionId, CreateAuthorizationPermissionRequest request, CancellationToken cancellationToken)
    {
        using var response = await SendAdminAsync(HttpMethod.Put,
            await AuthorizationPathAsync($"permission/scope/{EscapePathSegment(permissionId)}", cancellationToken), new
            {
                id = permissionId,
                name = request.Name,
                type = "scope",
                logic = "POSITIVE",
                decisionStrategy = "UNANIMOUS",
                resources = new[] { request.ResourceId },
                scopes = new[] { request.ScopeName },
                policies = request.PolicyIds
            }, cancellationToken);
    }

    public async Task DeleteAuthorizationPermissionAsync(string permissionId, CancellationToken cancellationToken)
    {
        using var response = await SendAdminAsync(HttpMethod.Delete,
            await AuthorizationPathAsync($"permission/{EscapePathSegment(permissionId)}", cancellationToken), null, cancellationToken);
    }

    private async Task<IdentityClient> GetClientByClientIdAsync(string clientId, CancellationToken cancellationToken) =>
        ToIdentityClient(await FindClientRepresentationAsync(clientId, cancellationToken));

    private async Task<KeycloakClientRepresentation> FindClientRepresentationAsync(string clientId, CancellationToken cancellationToken)
    {
        using var response = await SendAdminAsync(HttpMethod.Get, $"clients?clientId={Uri.EscapeDataString(clientId)}", null, cancellationToken);
        var clients = await response.Content.ReadFromJsonAsync<List<KeycloakClientRepresentation>>(cancellationToken: cancellationToken) ?? [];
        return clients.Count == 1 ? clients[0] : throw new KeycloakAdminException(clients.Count == 0 ? HttpStatusCode.NotFound : HttpStatusCode.Conflict);
    }

    private async Task<List<KeycloakRoleRepresentation>> GetRealmRoleRepresentationsAsync(CancellationToken cancellationToken)
    {
        using var response = await SendAdminAsync(HttpMethod.Get, "roles", null, cancellationToken);
        return await response.Content.ReadFromJsonAsync<List<KeycloakRoleRepresentation>>(cancellationToken: cancellationToken) ?? [];
    }

    private async Task<List<KeycloakRoleRepresentation>> GetRealmRoleRepresentationsForUserAsync(string userId, CancellationToken cancellationToken)
    {
        using var response = await SendAdminAsync(HttpMethod.Get, $"users/{EscapePathSegment(userId)}/role-mappings/realm", null, cancellationToken);
        return await response.Content.ReadFromJsonAsync<List<KeycloakRoleRepresentation>>(cancellationToken: cancellationToken) ?? [];
    }

    private async Task<T> GetAsync<T>(string path, CancellationToken cancellationToken)
    {
        using var response = await SendAdminAsync(HttpMethod.Get, path, null, cancellationToken);
        return await response.Content.ReadFromJsonAsync<T>(cancellationToken: cancellationToken)
            ?? throw new KeycloakAdminException(HttpStatusCode.BadGateway);
    }

    private async Task<string> AuthorizationPathAsync(string resourcePath, CancellationToken cancellationToken)
    {
        var client = await FindClientRepresentationAsync(_authorizationClientId, cancellationToken);
        return $"clients/{EscapePathSegment(client.Id)}/authz/resource-server/{resourcePath}";
    }

    private async Task<HttpResponseMessage> SendAdminAsync(HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        var token = await GetAccessTokenAsync(cancellationToken);
        var requestPath = $"admin/realms/{EscapePathSegment(_realm)}/{path}";
        using var request = new HttpRequestMessage(method, requestPath);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) request.Content = JsonContent.Create(body);
        var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.IsSuccessStatusCode) return response;
        var statusCode = response.StatusCode;
        response.Dispose();
        throw new KeycloakAdminException(statusCode);
    }

    private async Task<string> GetAccessTokenAsync(CancellationToken cancellationToken)
    {
        if (_accessToken is not null && _accessTokenExpiresAt > DateTimeOffset.UtcNow.AddSeconds(30)) return _accessToken;
        await _tokenLock.WaitAsync(cancellationToken);
        try
        {
            if (_accessToken is not null && _accessTokenExpiresAt > DateTimeOffset.UtcNow.AddSeconds(30)) return _accessToken;
            using var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["client_id"] = _provisionerClientId,
                ["client_secret"] = _provisionerClientSecret
            });
            using var response = await _httpClient.PostAsync(
                $"realms/{EscapePathSegment(_realm)}/protocol/openid-connect/token", content, cancellationToken);
            if (!response.IsSuccessStatusCode) throw new KeycloakAdminException(response.StatusCode);
            var token = await response.Content.ReadFromJsonAsync<KeycloakTokenResponse>(cancellationToken: cancellationToken)
                ?? throw new KeycloakAdminException(HttpStatusCode.BadGateway);
            if (string.IsNullOrWhiteSpace(token.AccessToken)) throw new KeycloakAdminException(HttpStatusCode.BadGateway);
            _accessToken = token.AccessToken;
            _accessTokenExpiresAt = DateTimeOffset.UtcNow.AddSeconds(Math.Max(1, token.ExpiresIn - 30));
            return _accessToken;
        }
        finally
        {
            _tokenLock.Release();
        }
    }

    private static string EscapePathSegment(string value) => Uri.EscapeDataString(value);

    private static bool IsAssignableRole(string roleName) =>
        !roleName.StartsWith("identity.", StringComparison.OrdinalIgnoreCase) &&
        !roleName.StartsWith("default-roles-", StringComparison.OrdinalIgnoreCase) &&
        !new[] { "realm-admin", "offline_access", "uma_authorization" }.Contains(roleName, StringComparer.OrdinalIgnoreCase);

    private static IdentityUser ToIdentityUser(KeycloakUserRepresentation user, IReadOnlyList<string>? roles) =>
        new(user.Id, user.Username, user.Email, user.FirstName, user.LastName, user.Enabled,
            user.RequiredActions.Contains("UPDATE_PASSWORD", StringComparer.Ordinal), roles);

    private static IdentityClient ToIdentityClient(KeycloakClientRepresentation client) =>
        new(client.ClientId, client.Name, client.PublicClient, client.ServiceAccountsEnabled);

    private sealed class KeycloakTokenResponse
    {
        [JsonPropertyName("access_token")]
        public string AccessToken { get; init; } = string.Empty;

        [JsonPropertyName("expires_in")]
        public int ExpiresIn { get; init; }
    }

    private sealed class KeycloakUserRepresentation
    {
        public string Id { get; init; } = string.Empty;
        public string Username { get; init; } = string.Empty;
        public string? Email { get; set; }
        public string? FirstName { get; set; }
        public string? LastName { get; set; }
        public bool Enabled { get; set; }
        public bool EmailVerified { get; set; }
        public List<string> RequiredActions { get; set; } = [];
    }

    private sealed class KeycloakRoleRepresentation
    {
        public string Id { get; init; } = string.Empty;
        public string Name { get; init; } = string.Empty;
        public string? Description { get; set; }
    }

    private sealed class KeycloakClientRepresentation
    {
        public string Id { get; init; } = string.Empty;
        public string ClientId { get; init; } = string.Empty;
        public string? Name { get; init; }
        public string? Protocol { get; init; }
        public bool PublicClient { get; init; }
        public bool ServiceAccountsEnabled { get; init; }
    }

    private sealed class KeycloakClientSecretRepresentation
    {
        public string? Value { get; init; }
    }

    private sealed class KeycloakAuthorizationResourceRepresentation
    {
        [JsonPropertyName("_id")]
        public string Id { get; init; } = string.Empty;

        public string Name { get; init; } = string.Empty;
        public string? DisplayName { get; init; }
        public string? Type { get; init; }
        public IReadOnlyList<string>? Uris { get; init; }
        public IReadOnlyList<AuthorizationScopeReference>? Scopes { get; init; }
    }
}