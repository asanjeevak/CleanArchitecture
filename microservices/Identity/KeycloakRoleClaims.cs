using System.Security.Claims;
using System.Text.Json;

namespace Microservices.Identity;

public static class KeycloakRoleClaims
{
    public static bool HasRealmRole(ClaimsPrincipal principal, string roleName)
    {
        foreach (var claim in principal.FindAll("realm_access"))
        {
            try
            {
                using var document = JsonDocument.Parse(claim.Value);
                if (!document.RootElement.TryGetProperty("roles", out var roles) || roles.ValueKind != JsonValueKind.Array) continue;
                if (roles.EnumerateArray().Any(role => role.ValueKind == JsonValueKind.String &&
                    string.Equals(role.GetString(), roleName, StringComparison.Ordinal))) return true;
            }
            catch (Exception exception) when (exception is JsonException or InvalidOperationException)
            {
            }
        }

        return false;
    }
}