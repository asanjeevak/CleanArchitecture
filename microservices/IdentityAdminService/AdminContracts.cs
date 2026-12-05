using System.Text.Json.Serialization;

namespace Microservices.IdentityAdminService;

public sealed record IdentityUser(
    string Id,
    string Username,
    string? Email,
    string? FirstName,
    string? LastName,
    bool Enabled,
    bool? PasswordSetupRequired,
    IReadOnlyList<string>? Roles);

public sealed record CreateIdentityUserRequest(
    string Username,
    string Email,
    string? FirstName,
    string? LastName,
    IReadOnlyList<string>? Roles);

public sealed record UpdateIdentityUserRequest(string Email, string? FirstName, string? LastName);

public sealed record AssignIdentityRolesRequest(IReadOnlyList<string> Roles);

public sealed record IdentityRole(string Id, string Name, string? Description);

public sealed record CreateIdentityRoleRequest(string Name, string? Description);

public sealed record UpdateIdentityRoleRequest(string? Description);

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum IdentityClientTemplate
{
    PublicPkce,
    ConfidentialService
}

public sealed record CreateIdentityClientRequest(
    string ClientId,
    IdentityClientTemplate Template,
    IReadOnlyList<string>? RedirectUris);

public sealed record IdentityClient(
    string ClientId,
    string? Name,
    bool PublicClient,
    bool ServiceAccountsEnabled);

public sealed record IdentityClientCreated(IdentityClient Client, string? SecretReference);

public sealed record CreateAuthorizationResourceRequest(
    string Name,
    string? DisplayName,
    string? Type,
    IReadOnlyList<string> Uris,
    IReadOnlyList<string> Scopes);

public sealed record CreateAuthorizationScopeRequest(string Name);

public sealed record CreateAuthorizationRolePolicyRequest(string Name, string RoleName);

public sealed record CreateAuthorizationPermissionRequest(
    string Name,
    string ResourceId,
    string ScopeName,
    IReadOnlyList<string> PolicyIds);

public sealed record AuthorizationResource(
    string Id,
    string Name,
    string? DisplayName,
    string? Type,
    IReadOnlyList<string>? Uris,
    IReadOnlyList<AuthorizationScopeReference>? Scopes);

public sealed record AuthorizationScopeReference(string Id, string Name);

public sealed record AuthorizationScope(string Id, string Name);

public sealed record AuthorizationPolicy(
    string Id,
    string Name,
    string Type,
    string? Logic,
    string? DecisionStrategy);

public sealed record AuthorizationPermission(
    string Id,
    string Name,
    string Type,
    IReadOnlyList<string>? Resources,
    IReadOnlyList<string>? Scopes,
    IReadOnlyList<string>? Policies);

public sealed record IdentityAuditEvent(string Action, string ActorId, string TargetId, string CorrelationId);