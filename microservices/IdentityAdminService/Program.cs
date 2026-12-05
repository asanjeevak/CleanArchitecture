using System.Net;
using System.Net.Mail;
using System.Security.Claims;
using System.Text.RegularExpressions;
using System.Threading.RateLimiting;
using Microservices.Identity;
using Microservices.IdentityAdminService;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.RateLimiting;

if (args.Contains("--healthcheck", StringComparer.Ordinal))
{
    using var healthClient = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
    try
    {
        using var healthResponse = await healthClient.GetAsync("http://127.0.0.1:8080/health/live");
        return healthResponse.IsSuccessStatusCode ? 0 : 1;
    }
    catch (HttpRequestException)
    {
        return 1;
    }
    catch (TaskCanceledException)
    {
        return 1;
    }
}

var builder = WebApplication.CreateBuilder(args);
var authority = RequiredConfiguration(builder.Configuration, "Authentication:Authority");
var audience = RequiredConfiguration(builder.Configuration, "Authentication:Audience");
var keycloakBaseAddress = RequiredConfiguration(builder.Configuration, "Keycloak:BaseAddress");
RequiredConfiguration(builder.Configuration, "Keycloak:Realm");
RequiredConfiguration(builder.Configuration, "Keycloak:ProvisionerClientId");
RequiredConfiguration(builder.Configuration, "Keycloak:ProvisionerClientSecret");
var emailActionsEnabled = builder.Configuration.GetValue<bool>("Keycloak:EmailActionsEnabled");
var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
if (!Uri.TryCreate(keycloakBaseAddress, UriKind.Absolute, out var keycloakUri))
{
    throw new InvalidOperationException("Keycloak base address must be an absolute URI.");
}
if (!builder.Environment.IsDevelopment() && keycloakUri.Scheme != Uri.UriSchemeHttps)
{
    throw new InvalidOperationException("Keycloak base address must use HTTPS outside Development.");
}
if (allowedOrigins.Any(origin => origin == "*" || !Uri.TryCreate(origin, UriKind.Absolute, out _)))
{
    throw new InvalidOperationException("CORS origins must be explicit absolute origins; wildcards are not allowed.");
}

var administrativeRoles = new[]
{
    "identity.users.read", "identity.users.write",
    "identity.roles.read", "identity.roles.write",
    "identity.clients.read", "identity.clients.write",
    "identity.authorization.read", "identity.authorization.write"
};

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
{
    OidcJwtConfiguration.Configure(options, authority, audience,
        builder.Configuration["Authentication:MetadataAddress"],
        requireHttpsMetadata: !builder.Configuration.GetValue<bool>("Authentication:AllowInsecureMetadata"));
});
builder.Services.AddAuthorization(options =>
{
    foreach (var role in administrativeRoles)
    {
        options.AddPolicy(role, policy => policy.RequireAuthenticatedUser()
            .RequireAssertion(context => KeycloakRoleClaims.HasRealmRole(context.User, role)));
    }
});
builder.Services.AddCors(options => options.AddPolicy("identity-admin-portal", policy =>
    policy.WithOrigins(allowedOrigins).AllowAnyHeader().AllowAnyMethod().WithExposedHeaders("Location")));
builder.Services.AddHttpClient<KeycloakAdminClient>(client =>
{
    client.BaseAddress = new Uri(keycloakUri.AbsoluteUri.TrimEnd('/') + "/");
    client.Timeout = TimeSpan.FromSeconds(10);
});
var secretStoreProvider = builder.Configuration["SecretStore:Provider"] ?? "None";
switch (secretStoreProvider)
{
    case "None":
        builder.Services.AddSingleton<IClientSecretStore, UnconfiguredClientSecretStore>();
        break;
    case "AwsSecretsManager":
        builder.Services.AddSingleton<IClientSecretStore, AwsSecretsManagerClientSecretStore>();
        break;
    case "AzureKeyVault":
        builder.Services.AddSingleton<IClientSecretStore, AzureKeyVaultClientSecretStore>();
        break;
    default:
        throw new InvalidOperationException("SecretStore:Provider must be None, AwsSecretsManager, or AzureKeyVault.");
}
builder.Services.AddTransient<ClientProvisioningService>();
builder.Services.AddRateLimiter(options => options.AddPolicy("identity-admin", context =>
{
    var partitionKey = context.User.FindFirstValue("sub") ?? context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
    return RateLimitPartition.GetFixedWindowLimiter(partitionKey, _ => new FixedWindowRateLimiterOptions
    {
        PermitLimit = 120,
        Window = TimeSpan.FromMinutes(1),
        QueueLimit = 0,
        AutoReplenishment = true
    });
}));
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();
builder.Logging.AddJsonConsole();

var app = builder.Build();
app.UseExceptionHandler(errorApp => errorApp.Run(async context =>
{
    var exception = context.Features.Get<IExceptionHandlerFeature>()?.Error;
    if (exception is OperationCanceledException && context.RequestAborted.IsCancellationRequested) return;
    var (statusCode, title) = exception switch
    {
        ArgumentException => (StatusCodes.Status400BadRequest, "Invalid request"),
        ClientSecretStoreUnavailableException => (StatusCodes.Status503ServiceUnavailable, "Client secret store unavailable"),
        KeycloakAdminException { StatusCode: HttpStatusCode.BadRequest } => (StatusCodes.Status422UnprocessableEntity, "Identity provider rejected the request"),
        KeycloakAdminException { StatusCode: HttpStatusCode.NotFound } => (StatusCodes.Status404NotFound, "Identity record not found"),
        KeycloakAdminException { StatusCode: HttpStatusCode.Conflict } => (StatusCodes.Status409Conflict, "Identity record conflict"),
        KeycloakAdminException => (StatusCodes.Status502BadGateway, "Identity provider request failed"),
        HttpRequestException => (StatusCodes.Status503ServiceUnavailable, "Identity provider unavailable"),
        _ => (StatusCodes.Status500InternalServerError, "Request could not be completed")
    };
    await Results.Problem(statusCode: statusCode, title: title,
        detail: statusCode < 500 ? "Check the request and retry." : "The operation failed safely; no credentials or provider details are exposed.")
        .ExecuteAsync(context);
}));
app.UseRouting();
app.UseCors("identity-admin-portal");
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();
app.Use(async (context, next) =>
{
    var isAdminRequest = context.Request.Path.StartsWithSegments("/api/admin");
    if (isAdminRequest)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.Pragma = "no-cache";
    }
    await next();
    if (isAdminRequest && context.Response.StatusCode >= StatusCodes.Status400BadRequest)
    {
        context.RequestServices.GetRequiredService<ILogger<Program>>().LogWarning(
            "Identity admin request failed endpoint {Endpoint} actor {ActorId} status {StatusCode} correlation {CorrelationId}",
            context.GetEndpoint()?.DisplayName ?? "unknown",
            context.User.FindFirstValue("sub") ?? "anonymous",
            context.Response.StatusCode,
            context.TraceIdentifier);
    }
});
if (app.Environment.IsDevelopment()) app.MapOpenApi();

app.MapGet("/health/live", () => Results.Ok(new { status = "Healthy" })).AllowAnonymous();
app.MapGet("/health/ready", async (KeycloakAdminClient keycloak, CancellationToken cancellationToken) =>
{
    try
    {
        await keycloak.CheckReadyAsync(cancellationToken);
        return Results.Ok(new { status = "Healthy" });
    }
    catch (Exception exception) when (exception is KeycloakAdminException or HttpRequestException or TaskCanceledException)
    {
        return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
    }
}).AllowAnonymous();

var admin = app.MapGroup("/api/admin").RequireRateLimiting("identity-admin");
var users = admin.MapGroup("/users");
users.MapGet("/", async (string? search, int? first, int? max, KeycloakAdminClient keycloak, CancellationToken cancellationToken) =>
{
    var offset = first ?? 0;
    var limit = max ?? 50;
    if (offset < 0 || limit is < 1 or > 100 || search?.Length > 128)
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["pagination"] = ["Use first >= 0, max between 1 and 100, and search up to 128 characters."] });
    return Results.Ok(await keycloak.SearchUsersAsync(search, offset, limit, cancellationToken));
}).RequireAuthorization("identity.users.read");

users.MapPost("/", async (CreateIdentityUserRequest request, HttpContext context, KeycloakAdminClient keycloak,
    ILogger<Program> logger, CancellationToken cancellationToken) =>
{
    var error = ValidateUser(request.Username, request.Email, request.FirstName, request.LastName, request.Roles);
    if (error is not null) return Results.ValidationProblem(error);
    var normalized = request with
    {
        Username = request.Username.Trim(),
        Email = request.Email.Trim(),
        FirstName = request.FirstName?.Trim(),
        LastName = request.LastName?.Trim(),
        Roles = NormalizeRoles(request.Roles)
    };
    var user = await keycloak.CreateUserAsync(normalized, cancellationToken);
    try
    {
        await keycloak.SetAssignableRealmRolesAsync(user.Id, normalized.Roles ?? [], cancellationToken);
        user = await keycloak.GetUserAsync(user.Id, cancellationToken);
    }
    catch
    {
        await keycloak.DeleteUserAsync(user.Id, CancellationToken.None);
        throw;
    }

    Audit(logger, context, "user.create", user.Id);
    return Results.Created($"/api/admin/users/{user.Id}", user);
}).RequireAuthorization("identity.users.write");

users.MapGet("/{userId}", async (string userId, KeycloakAdminClient keycloak, CancellationToken cancellationToken) =>
{
    if (!Guid.TryParse(userId, out _)) return Results.NotFound();
    return Results.Ok(await keycloak.GetUserAsync(userId, cancellationToken));
}).RequireAuthorization("identity.users.read");

users.MapPost("/{userId}/password-setup-email", async (string userId, HttpContext context, KeycloakAdminClient keycloak,
    ILogger<Program> logger, CancellationToken cancellationToken) =>
{
    if (!Guid.TryParse(userId, out _)) return Results.NotFound();
    if (!emailActionsEnabled) return Results.Conflict(new { title = "Keycloak email actions are not configured." });
    await keycloak.SendPasswordSetupEmailAsync(userId, cancellationToken);
    Audit(logger, context, "user.password-setup-email", userId);
    return Results.NoContent();
}).RequireAuthorization("identity.users.write");

users.MapPut("/{userId}", async (string userId, UpdateIdentityUserRequest request, HttpContext context,
    KeycloakAdminClient keycloak, ILogger<Program> logger, CancellationToken cancellationToken) =>
{
    var error = ValidateUser("valid-user", request.Email, request.FirstName, request.LastName, null);
    if (!Guid.TryParse(userId, out _)) return Results.NotFound();
    if (error is not null) return Results.ValidationProblem(error);
    await keycloak.UpdateUserAsync(userId, request with
    {
        Email = request.Email.Trim(),
        FirstName = request.FirstName?.Trim(),
        LastName = request.LastName?.Trim()
    }, cancellationToken);
    Audit(logger, context, "user.update", userId);
    return Results.NoContent();
}).RequireAuthorization("identity.users.write");

users.MapPost("/{userId}/disable", async (string userId, HttpContext context, KeycloakAdminClient keycloak,
    ILogger<Program> logger, CancellationToken cancellationToken) =>
{
    if (!Guid.TryParse(userId, out _)) return Results.NotFound();
    var actorId = context.User.FindFirstValue("sub");
    if (string.Equals(userId, actorId, StringComparison.Ordinal)) return Results.Conflict(new { title = "You cannot disable your own account." });
    var roles = await keycloak.GetUserRealmRoleNamesAsync(userId, cancellationToken);
    if (roles.Any(role => role.StartsWith("identity.", StringComparison.OrdinalIgnoreCase)))
        return Results.Conflict(new { title = "Administrative accounts must be managed through the separate Keycloak break-glass procedure." });
    await keycloak.DisableUserAsync(userId, cancellationToken);
    Audit(logger, context, "user.disable", userId);
    return Results.NoContent();
}).RequireAuthorization("identity.users.write");

users.MapPut("/{userId}/roles", async (string userId, AssignIdentityRolesRequest request, HttpContext context,
    KeycloakAdminClient keycloak, ILogger<Program> logger, CancellationToken cancellationToken) =>
{
    if (!Guid.TryParse(userId, out _)) return Results.NotFound();
    var roles = NormalizeRoles(request.Roles);
    if (roles.Length > 20 || roles.Any(role => !IsValidRoleName(role) || IsAdministrativeRole(role)))
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["roles"] = ["Only valid non-administrative realm roles can be assigned through this API."] });
    await keycloak.SetAssignableRealmRolesAsync(userId, roles, cancellationToken);
    Audit(logger, context, "user.roles.update", userId);
    return Results.NoContent();
}).RequireAuthorization("identity.users.write");

var rolesGroup = admin.MapGroup("/roles");
rolesGroup.MapGet("/", async (KeycloakAdminClient keycloak, CancellationToken cancellationToken) =>
    Results.Ok(await keycloak.GetRealmRolesAsync(cancellationToken)))
    .RequireAuthorization("identity.roles.read");
rolesGroup.MapPost("/", async (CreateIdentityRoleRequest request, HttpContext context, KeycloakAdminClient keycloak,
    ILogger<Program> logger, CancellationToken cancellationToken) =>
{
    if (!IsValidRoleName(request.Name) || IsAdministrativeRole(request.Name))
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["name"] = ["Use a valid non-administrative role name."] });
    var role = await keycloak.CreateRealmRoleAsync(request with { Name = request.Name.Trim(), Description = request.Description?.Trim() }, cancellationToken);
    Audit(logger, context, "role.create", role.Id);
    return Results.Created($"/api/admin/roles/{role.Name}", role);
}).RequireAuthorization("identity.roles.write");
rolesGroup.MapPut("/{roleName}", async (string roleName, UpdateIdentityRoleRequest request, HttpContext context,
    KeycloakAdminClient keycloak, ILogger<Program> logger, CancellationToken cancellationToken) =>
{
    if (!IsValidRoleName(roleName) || IsAdministrativeRole(roleName))
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["name"] = ["Administrative and invalid roles cannot be changed through this API."] });
    await keycloak.UpdateRealmRoleAsync(roleName, new CreateIdentityRoleRequest(roleName, request.Description?.Trim()), cancellationToken);
    Audit(logger, context, "role.update", roleName);
    return Results.NoContent();
}).RequireAuthorization("identity.roles.write");
rolesGroup.MapDelete("/{roleName}", async (string roleName, HttpContext context, KeycloakAdminClient keycloak,
    ILogger<Program> logger, CancellationToken cancellationToken) =>
{
    if (!IsValidRoleName(roleName) || IsAdministrativeRole(roleName))
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["name"] = ["Administrative and invalid roles cannot be deleted through this API."] });
    await keycloak.DeleteRealmRoleAsync(roleName, cancellationToken);
    Audit(logger, context, "role.delete", roleName);
    return Results.NoContent();
}).RequireAuthorization("identity.roles.write");

var clients = admin.MapGroup("/clients");
clients.MapGet("/", async (int? first, int? max, KeycloakAdminClient keycloak, CancellationToken cancellationToken) =>
{
    var offset = first ?? 0;
    var limit = max ?? 50;
    if (offset < 0 || limit is < 1 or > 100)
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["pagination"] = ["Use first >= 0 and max between 1 and 100."] });
    return Results.Ok(await keycloak.GetClientsAsync(offset, limit, cancellationToken));
}).RequireAuthorization("identity.clients.read");
clients.MapPost("/", async (CreateIdentityClientRequest request, HttpContext context, ClientProvisioningService provisioner,
    ILogger<Program> logger, CancellationToken cancellationToken) =>
{
    if (!IsValidClientId(request.ClientId))
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["clientId"] = ["Client ID must be 3–64 letters, digits, dots, underscores, or hyphens and may not be reserved."] });
    if (!Enum.IsDefined(request.Template))
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["template"] = ["Choose an approved client template."] });
    var redirectUris = request.RedirectUris ?? [];
    if (request.Template == IdentityClientTemplate.PublicPkce && !AreSafeRedirectUris(redirectUris))
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["redirectUris"] = ["Provide 1–10 exact HTTPS redirect URIs, or loopback HTTP URIs for local development; wildcards are not allowed."] });
    if (request.Template == IdentityClientTemplate.ConfidentialService && redirectUris.Count > 0)
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["redirectUris"] = ["Confidential service clients cannot have browser redirect URIs."] });
    var created = await provisioner.CreateAsync(request with { ClientId = request.ClientId.Trim(), RedirectUris = redirectUris }, cancellationToken);
    Audit(logger, context, "client.create", created.Client.ClientId);
    return Results.Created($"/api/admin/clients/{created.Client.ClientId}", created);
}).RequireAuthorization("identity.clients.write");

var authorization = admin.MapGroup("/authorization");
var authorizationRead = authorization.RequireAuthorization("identity.authorization.read");
authorizationRead.MapGet("/resources", async (KeycloakAdminClient keycloak, CancellationToken cancellationToken) =>
    Results.Ok(await keycloak.GetAuthorizationResourcesAsync(cancellationToken)));
authorizationRead.MapGet("/scopes", async (KeycloakAdminClient keycloak, CancellationToken cancellationToken) =>
    Results.Ok(await keycloak.GetAuthorizationScopesAsync(cancellationToken)));
authorizationRead.MapGet("/policies", async (KeycloakAdminClient keycloak, CancellationToken cancellationToken) =>
    Results.Ok(await keycloak.GetAuthorizationPoliciesAsync(cancellationToken)));
authorizationRead.MapGet("/permissions", async (KeycloakAdminClient keycloak, CancellationToken cancellationToken) =>
    Results.Ok(await keycloak.GetAuthorizationPermissionsAsync(cancellationToken)));

var authorizationWrite = authorization.MapGroup("").RequireAuthorization("identity.authorization.write");
authorizationWrite.MapPost("/resources", async (CreateAuthorizationResourceRequest request, HttpContext context,
    KeycloakAdminClient keycloak, ILogger<Program> logger, CancellationToken cancellationToken) =>
{
    if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Length > 128 || request.Uris is null || request.Scopes is null ||
        request.Uris.Count is < 1 or > 20 ||
        request.Uris.Any(uri => string.IsNullOrWhiteSpace(uri) || !uri.StartsWith("/", StringComparison.Ordinal)) ||
        request.Scopes.Count is < 1 or > 20 || request.Scopes.Any(scope => !IsValidRoleName(scope)))
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["resource"] = ["Resource names, relative URIs, and 1–20 valid scopes are required."] });
    var resource = await keycloak.CreateAuthorizationResourceAsync(request, cancellationToken);
    Audit(logger, context, "authorization.resource.create", resource.Id);
    return Results.Created($"/api/admin/authorization/resources/{resource.Id}", resource);
});
authorizationWrite.MapPut("/resources/{resourceId}", async (string resourceId, CreateAuthorizationResourceRequest request,
    HttpContext context, KeycloakAdminClient keycloak, ILogger<Program> logger, CancellationToken cancellationToken) =>
{
    if (!Guid.TryParse(resourceId, out _) || string.IsNullOrWhiteSpace(request.Name) || request.Name.Length > 128 ||
        request.Uris is null || request.Scopes is null ||
        request.Uris.Count is < 1 or > 20 || request.Uris.Any(uri => string.IsNullOrWhiteSpace(uri) || !uri.StartsWith("/", StringComparison.Ordinal)) ||
        request.Scopes.Count is < 1 or > 20 || request.Scopes.Any(scope => !IsValidRoleName(scope)))
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["resource"] = ["Resource id, names, relative URIs, and valid scopes are required."] });
    await keycloak.UpdateAuthorizationResourceAsync(resourceId, request, cancellationToken);
    Audit(logger, context, "authorization.resource.update", resourceId);
    return Results.NoContent();
});
authorizationWrite.MapDelete("/resources/{resourceId}", async (string resourceId, HttpContext context,
    KeycloakAdminClient keycloak, ILogger<Program> logger, CancellationToken cancellationToken) =>
{
    if (!Guid.TryParse(resourceId, out _)) return Results.NotFound();
    await keycloak.DeleteAuthorizationResourceAsync(resourceId, cancellationToken);
    Audit(logger, context, "authorization.resource.delete", resourceId);
    return Results.NoContent();
});
authorizationWrite.MapPost("/scopes", async (CreateAuthorizationScopeRequest request, HttpContext context,
    KeycloakAdminClient keycloak, ILogger<Program> logger, CancellationToken cancellationToken) =>
{
    if (!IsValidRoleName(request.Name)) return Results.ValidationProblem(new Dictionary<string, string[]> { ["name"] = ["Scope name is invalid."] });
    await keycloak.CreateAuthorizationScopeAsync(request, cancellationToken);
    Audit(logger, context, "authorization.scope.create", request.Name);
    return Results.Accepted();
});
authorizationWrite.MapPut("/scopes/{scopeId}", async (string scopeId, CreateAuthorizationScopeRequest request,
    HttpContext context, KeycloakAdminClient keycloak, ILogger<Program> logger, CancellationToken cancellationToken) =>
{
    if (!Guid.TryParse(scopeId, out _) || !IsValidRoleName(request.Name))
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["scope"] = ["Scope id and name are invalid."] });
    await keycloak.UpdateAuthorizationScopeAsync(scopeId, request, cancellationToken);
    Audit(logger, context, "authorization.scope.update", scopeId);
    return Results.NoContent();
});
authorizationWrite.MapDelete("/scopes/{scopeId}", async (string scopeId, HttpContext context,
    KeycloakAdminClient keycloak, ILogger<Program> logger, CancellationToken cancellationToken) =>
{
    if (!Guid.TryParse(scopeId, out _)) return Results.NotFound();
    await keycloak.DeleteAuthorizationScopeAsync(scopeId, cancellationToken);
    Audit(logger, context, "authorization.scope.delete", scopeId);
    return Results.NoContent();
});
authorizationWrite.MapPost("/policies/roles", async (CreateAuthorizationRolePolicyRequest request, HttpContext context,
    KeycloakAdminClient keycloak, ILogger<Program> logger, CancellationToken cancellationToken) =>
{
    if (!IsValidRoleName(request.Name) || !IsValidRoleName(request.RoleName) || IsAdministrativeRole(request.RoleName))
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["policy"] = ["Policy and non-administrative role names must be valid."] });
    await keycloak.CreateRolePolicyAsync(request, cancellationToken);
    Audit(logger, context, "authorization.policy.create", request.Name);
    return Results.Accepted();
});
authorizationWrite.MapPut("/policies/roles/{policyId}", async (string policyId, CreateAuthorizationRolePolicyRequest request,
    HttpContext context, KeycloakAdminClient keycloak, ILogger<Program> logger, CancellationToken cancellationToken) =>
{
    if (!Guid.TryParse(policyId, out _) || !IsValidRoleName(request.Name) || !IsValidRoleName(request.RoleName) || IsAdministrativeRole(request.RoleName))
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["policy"] = ["Policy id and non-administrative role names must be valid."] });
    await keycloak.UpdateRolePolicyAsync(policyId, request, cancellationToken);
    Audit(logger, context, "authorization.policy.update", policyId);
    return Results.NoContent();
});
authorizationWrite.MapDelete("/policies/{policyId}", async (string policyId, HttpContext context,
    KeycloakAdminClient keycloak, ILogger<Program> logger, CancellationToken cancellationToken) =>
{
    if (!Guid.TryParse(policyId, out _)) return Results.NotFound();
    await keycloak.DeleteAuthorizationPolicyAsync(policyId, cancellationToken);
    Audit(logger, context, "authorization.policy.delete", policyId);
    return Results.NoContent();
});
authorizationWrite.MapPost("/permissions/scopes", async (CreateAuthorizationPermissionRequest request, HttpContext context,
    KeycloakAdminClient keycloak, ILogger<Program> logger, CancellationToken cancellationToken) =>
{
    if (!IsValidRoleName(request.Name) || !Guid.TryParse(request.ResourceId, out _) || !IsValidRoleName(request.ScopeName) ||
        request.PolicyIds is null ||
        request.PolicyIds.Count is < 1 or > 20 || request.PolicyIds.Any(id => !Guid.TryParse(id, out _)))
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["permission"] = ["Permission references are invalid."] });
    await keycloak.CreateScopePermissionAsync(request, cancellationToken);
    Audit(logger, context, "authorization.permission.create", request.Name);
    return Results.Accepted();
});
authorizationWrite.MapPut("/permissions/scopes/{permissionId}", async (string permissionId, CreateAuthorizationPermissionRequest request,
    HttpContext context, KeycloakAdminClient keycloak, ILogger<Program> logger, CancellationToken cancellationToken) =>
{
    if (!Guid.TryParse(permissionId, out _) || !IsValidRoleName(request.Name) || !Guid.TryParse(request.ResourceId, out _) ||
        request.PolicyIds is null ||
        !IsValidRoleName(request.ScopeName) || request.PolicyIds.Count is < 1 or > 20 || request.PolicyIds.Any(id => !Guid.TryParse(id, out _)))
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["permission"] = ["Permission references are invalid."] });
    await keycloak.UpdateScopePermissionAsync(permissionId, request, cancellationToken);
    Audit(logger, context, "authorization.permission.update", permissionId);
    return Results.NoContent();
});
authorizationWrite.MapDelete("/permissions/{permissionId}", async (string permissionId, HttpContext context,
    KeycloakAdminClient keycloak, ILogger<Program> logger, CancellationToken cancellationToken) =>
{
    if (!Guid.TryParse(permissionId, out _)) return Results.NotFound();
    await keycloak.DeleteAuthorizationPermissionAsync(permissionId, cancellationToken);
    Audit(logger, context, "authorization.permission.delete", permissionId);
    return Results.NoContent();
});

await app.RunAsync();
return 0;

static string RequiredConfiguration(IConfiguration configuration, string key) =>
    configuration[key] is { Length: > 0 } value ? value : throw new InvalidOperationException($"Required configuration '{key}' is missing.");

static Dictionary<string, string[]>? ValidateUser(string username, string email, string? firstName, string? lastName, IReadOnlyList<string>? roles)
{
    var errors = new Dictionary<string, string[]>();
    if (string.IsNullOrWhiteSpace(username) || username.Trim().Length > 128 ||
        !Regex.IsMatch(username.Trim(), "^[A-Za-z0-9._@-]+$")) errors["username"] = ["Username must be 1–128 safe characters."];
    if (string.IsNullOrWhiteSpace(email) || email.Trim().Length > 254 || !MailAddress.TryCreate(email.Trim(), out _))
        errors["email"] = ["A valid email address up to 254 characters is required."];
    if (firstName?.Length > 120 || lastName?.Length > 120) errors["name"] = ["Names must be 120 characters or fewer."];
    var roleNames = NormalizeRoles(roles);
    if (roleNames.Length > 20 || roleNames.Any(role => !IsValidRoleName(role) || IsAdministrativeRole(role)))
        errors["roles"] = ["Only valid non-administrative roles can be assigned through this API."];
    return errors.Count == 0 ? null : errors;
}

static string[] NormalizeRoles(IReadOnlyList<string>? roles) => roles?.Where(role => !string.IsNullOrWhiteSpace(role)).Select(role => role!.Trim())
    .Distinct(StringComparer.Ordinal).ToArray() ?? [];

static bool IsValidRoleName(string? value) => value is { Length: > 0 and <= 64 } && Regex.IsMatch(value, "^[A-Za-z][A-Za-z0-9._-]*$");

static bool IsAdministrativeRole(string value) => value.StartsWith("identity.", StringComparison.OrdinalIgnoreCase) ||
    value.StartsWith("default-roles-", StringComparison.OrdinalIgnoreCase) ||
    value.Equals("realm-admin", StringComparison.OrdinalIgnoreCase) ||
    value.Equals("offline_access", StringComparison.OrdinalIgnoreCase) ||
    value.Equals("uma_authorization", StringComparison.OrdinalIgnoreCase);

static bool IsValidClientId(string? value) => value is { Length: >= 3 and <= 64 } &&
    Regex.IsMatch(value, "^[A-Za-z0-9][A-Za-z0-9._-]*$") &&
    !new[] { "account", "account-console", "admin-cli", "broker", "realm-management", "security-admin-console" }
        .Contains(value, StringComparer.OrdinalIgnoreCase) &&
    !value.StartsWith("cleanarchitecture-", StringComparison.OrdinalIgnoreCase);

static bool AreSafeRedirectUris(IReadOnlyList<string> redirectUris) => redirectUris.Count is > 0 and <= 10 &&
    redirectUris.All(uri => !string.IsNullOrWhiteSpace(uri) && !uri.Contains('*') && Uri.TryCreate(uri, UriKind.Absolute, out var parsed) &&
        (parsed.Scheme == Uri.UriSchemeHttps || parsed.Scheme == Uri.UriSchemeHttp && parsed.IsLoopback) &&
        string.IsNullOrEmpty(parsed.UserInfo) && string.IsNullOrEmpty(parsed.Fragment));

static void Audit(ILogger logger, HttpContext context, string action, string targetId) =>
    logger.LogInformation("Identity admin action {Action} actor {ActorId} target {TargetId} result {Result} correlation {CorrelationId}",
        action, context.User.FindFirstValue("sub") ?? "unknown", targetId, "Succeeded", context.TraceIdentifier);

public partial class Program { }