using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;

namespace Microservices.CatalogService;

public enum CatalogAuthorizationMode
{
    TokenPermissions,
    RemoteDecision
}

public sealed record CatalogAuthorizationSettings(
    string? TokenEndpoint,
    string Audience,
    int RemoteDecisionConcurrencyLimit);

public interface ICatalogAuthorizationEvaluator
{
    Task<bool> IsAllowedAsync(
        ClaimsPrincipal caller,
        string? bearerToken,
        string resourceName,
        string scopeName,
        CancellationToken cancellationToken);
}

public sealed class TokenPermissionAuthorizationEvaluator : ICatalogAuthorizationEvaluator
{
    public Task<bool> IsAllowedAsync(
        ClaimsPrincipal caller,
        string? bearerToken,
        string resourceName,
        string scopeName,
        CancellationToken cancellationToken) =>
        Task.FromResult(CatalogPermissionClaimReader.HasPermission(caller, resourceName, scopeName));
}

public sealed class RemoteDecisionAuthorizationEvaluator(RemoteAuthorizationDecisionClient remoteDecision)
    : ICatalogAuthorizationEvaluator
{
    public Task<bool> IsAllowedAsync(
        ClaimsPrincipal caller,
        string? bearerToken,
        string resourceName,
        string scopeName,
        CancellationToken cancellationToken) =>
        string.IsNullOrWhiteSpace(bearerToken)
            ? Task.FromResult(false)
            : remoteDecision.IsAllowedAsync(bearerToken, resourceName, scopeName, cancellationToken);
}

public sealed class CatalogPermissionRequirement(string resourceName, string scopeName) : IAuthorizationRequirement
{
    public string ResourceName { get; } = resourceName;
    public string ScopeName { get; } = scopeName;
}

public sealed class CatalogPermissionHandler(
    ICatalogAuthorizationEvaluator evaluator,
    IHttpContextAccessor httpContextAccessor)
    : AuthorizationHandler<CatalogPermissionRequirement>
{
    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        CatalogPermissionRequirement requirement)
    {
        var httpContext = httpContextAccessor.HttpContext;
        string? bearerToken = null;
        if (httpContext is not null &&
            AuthenticationHeaderValue.TryParse(httpContext.Request.Headers.Authorization, out var authorization) &&
            string.Equals(authorization.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase))
        {
            bearerToken = authorization.Parameter;
        }

        if (await evaluator.IsAllowedAsync(
                context.User,
                bearerToken,
                requirement.ResourceName,
                requirement.ScopeName,
                httpContext?.RequestAborted ?? CancellationToken.None))
        {
            context.Succeed(requirement);
        }
    }
}

public sealed class RemoteAuthorizationDecisionClient(
    HttpClient httpClient,
    CatalogAuthorizationSettings settings,
    ILogger<RemoteAuthorizationDecisionClient> logger)
{
    public async Task<bool> IsAllowedAsync(
        string userAccessToken,
        string resourceName,
        string scopeName,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, settings.TokenEndpoint)
        {
            Content = new FormUrlEncodedContent(
            [
                new KeyValuePair<string, string>("grant_type", "urn:ietf:params:oauth:grant-type:uma-ticket"),
                new KeyValuePair<string, string>("audience", settings.Audience),
                new KeyValuePair<string, string>("permission", $"{resourceName}#{scopeName}"),
                new KeyValuePair<string, string>("response_mode", "decision")
            ])
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", userAccessToken);

        try
        {
            using var response = await httpClient.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode) return false;

            await using var responseStream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(responseStream, cancellationToken: cancellationToken);
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                   document.RootElement.TryGetProperty("result", out var result) &&
                   result.ValueKind == JsonValueKind.True;
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "Keycloak authorization decision timed out; denying catalog access.");
            return false;
        }
        catch (HttpRequestException exception)
        {
            logger.LogWarning(exception, "Keycloak authorization decision failed; denying catalog access.");
            return false;
        }
        catch (JsonException exception)
        {
            logger.LogWarning(exception, "Keycloak authorization decision was malformed; denying catalog access.");
            return false;
        }
    }
}

public static class CatalogPermissionClaimReader
{
    public static bool HasPermission(ClaimsPrincipal user, string resourceName, string scopeName)
    {
        foreach (var claim in user.FindAll("authorization").Concat(user.FindAll("authorization.permissions")))
        {
            try
            {
                using var document = JsonDocument.Parse(claim.Value);
                var permissions = claim.Type == "authorization.permissions"
                    ? document.RootElement
                    : document.RootElement.ValueKind == JsonValueKind.Object &&
                      document.RootElement.TryGetProperty("permissions", out var nestedPermissions)
                        ? nestedPermissions
                        : default;

                if (permissions.ValueKind == JsonValueKind.Array && permissions.EnumerateArray()
                    .Any(permission => Matches(permission, resourceName, scopeName)))
                    return true;
                if (permissions.ValueKind == JsonValueKind.Object && Matches(permissions, resourceName, scopeName))
                    return true;
            }
            catch (JsonException)
            {
                // Malformed or unexpected permission claims are never treated as a grant.
            }
        }

        return false;
    }

    private static bool Matches(JsonElement permission, string resourceName, string scopeName) =>
        permission.ValueKind == JsonValueKind.Object &&
        permission.TryGetProperty("rsname", out var resource) &&
        resource.ValueKind == JsonValueKind.String &&
        string.Equals(resource.GetString(), resourceName, StringComparison.Ordinal) &&
        permission.TryGetProperty("scopes", out var scopes) &&
        scopes.ValueKind == JsonValueKind.Array &&
        scopes.EnumerateArray().Any(scope =>
            scope.ValueKind == JsonValueKind.String && string.Equals(scope.GetString(), scopeName, StringComparison.Ordinal));
}