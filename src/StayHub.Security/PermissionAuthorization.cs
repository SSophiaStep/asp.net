using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Logging;

namespace StayHub.Security;

/// <summary>Вимога: у користувача (токена) має бути permission.</summary>
public sealed class PermissionRequirement(string permission) : IAuthorizationRequirement
{
    public string Permission { get; } = permission;
}

/// <summary>
/// [RequirePermission("orders:create")] — політика з іменем самого permission ("perm:orders:create").
/// Ставиться на КОЖЕН endpoint за таблицями 3.3.1–3.3.3; рішення приймає мікросервіс локально, без звернення до IdP.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public sealed class RequirePermissionAttribute(string permission) : AuthorizeAttribute(PolicyPrefix + permission)
{
    public const string PolicyPrefix = "perm:";
    public string Permission { get; } = permission;
}

/// <summary>
/// Перевіряє permission у токені будь-якого з трьох видавців:
/// <list type="number">
/// <item>Keycloak (Ч. 3): claim authorization.permissions — масив {rsname, scopes[]} (RPT) або об'єкт {rsname: [scopes]} (protocol mapper);</item>
/// <item>Duende IdentityServer (Ч. 2): claim scope — scope покриває набір permissions (Scopes.Grants);</item>
/// <item>Auth Service на ASP.NET Identity (Ч. 1): ролі User / Admin → permissions за матрицею (Permissions.ByRole).</item>
/// </list>
/// Немає потрібного permission → 403 (а не 500).
/// </summary>
public sealed class PermissionAuthorizationHandler(ILogger<PermissionAuthorizationHandler> logger)
    : AuthorizationHandler<PermissionRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, PermissionRequirement requirement)
    {
        if (context.User.Identity?.IsAuthenticated != true) return Task.CompletedTask;

        var granted = GetPermissions(context.User);
        if (granted.Contains(requirement.Permission))
            context.Succeed(requirement);
        else
            logger.LogInformation("Permission {Permission} denied for {User} (granted: {Granted})",
                requirement.Permission, context.User.FindFirst("sub")?.Value ?? context.User.FindFirst("client_id")?.Value, granted);
        return Task.CompletedTask;
    }

    public static HashSet<string> GetPermissions(ClaimsPrincipal user)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);

        // 1) Keycloak: authorization.permissions
        foreach (var claim in user.FindAll("authorization"))
            ReadKeycloakPermissions(claim.Value, result);

        // 2) IdentityServer: scope (окремі claims або рядок через пробіл). Токен з API-scopes обмежений саме ними:
        //    навіть Admin, що отримав токен лише зі scope orders.read, не має доступу до payments (принцип найменших привілеїв).
        var apiScopes = user.FindAll("scope").SelectMany(c => c.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Where(Scopes.Grants.ContainsKey).ToList();
        foreach (var scope in apiScopes) result.UnionWith(Scopes.Grants[scope]);
        if (apiScopes.Count > 0) return result;

        // 3) ролі (Auth Service: role = User / Admin; Keycloak realm_access.roles теж підтримуються)
        foreach (var role in user.FindAll("role").Concat(user.FindAll(ClaimTypes.Role)).Select(c => c.Value).Concat(RealmRoles(user)))
            if (Permissions.ByRole.TryGetValue(role, out var perms)) result.UnionWith(perms);

        return result;
    }

    private static void ReadKeycloakPermissions(string json, HashSet<string> result)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("permissions", out var permissions)) return;

            if (permissions.ValueKind == JsonValueKind.Array)                       // RPT: [{ rsname, scopes: [...] }]
                foreach (var p in permissions.EnumerateArray())
                {
                    if (p.TryGetProperty("scopes", out var scopes))
                        result.UnionWith(scopes.EnumerateArray().Select(s => s.GetString()!).Where(s => s is not null));
                }
            else if (permissions.ValueKind == JsonValueKind.Object)                 // mapper: { "orders-api": [...] }
                foreach (var rs in permissions.EnumerateObject())
                    result.UnionWith(rs.Value.ValueKind == JsonValueKind.Array
                        ? rs.Value.EnumerateArray().Select(s => s.GetString()!).Where(s => s is not null)
                        : [rs.Value.GetString()!]);
        }
        catch (JsonException) { }
    }

    private static IEnumerable<string> RealmRoles(ClaimsPrincipal user)
    {
        var realmAccess = user.FindFirst("realm_access")?.Value;
        if (realmAccess is null) return [];
        try
        {
            using var doc = JsonDocument.Parse(realmAccess);
            return doc.RootElement.TryGetProperty("roles", out var roles)
                ? roles.EnumerateArray().Select(r => r.GetString()!).Where(r => r is not null).ToList()
                : [];
        }
        catch (JsonException) { return []; }
    }
}

/// <summary>Створює політику "perm:{permission}" на льоту — не треба реєструвати кожну окремо.</summary>
public sealed class PermissionPolicyProvider(Microsoft.Extensions.Options.IOptions<AuthorizationOptions> options)
    : DefaultAuthorizationPolicyProvider(options)
{
    public override async Task<AuthorizationPolicy?> GetPolicyAsync(string policyName)
    {
        if (policyName.StartsWith(RequirePermissionAttribute.PolicyPrefix, StringComparison.Ordinal))
            return new AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser()
                .AddRequirements(new PermissionRequirement(policyName[RequirePermissionAttribute.PolicyPrefix.Length..]))
                .Build();
        return await base.GetPolicyAsync(policyName);
    }
}
