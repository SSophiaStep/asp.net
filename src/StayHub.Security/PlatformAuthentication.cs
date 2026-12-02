using System.IdentityModel.Tokens.Jwt;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;

namespace StayHub.Security;

/// <summary>Налаштування JWT Auth Service (Ч. 1). Секрет — лише з параметра AppHost / user secrets, не з репозиторію.</summary>
public sealed class JwtSettings
{
    public const string Section = "Jwt";
    public string Issuer { get; set; } = "stayhub-auth";
    public string Audience { get; set; } = "stayhub-api";
    public string SecretKey { get; set; } = "";
    public int AccessTokenMinutes { get; set; } = 15;
    public int RefreshTokenDays { get; set; } = 7;

    public SymmetricSecurityKey SigningKey => new(Encoding.UTF8.GetBytes(SecretKey));
}

public static class PlatformAuthentication
{
    /// <summary>Схема за замовчуванням: за claim "iss" токена обирає одну з трьох нижче.</summary>
    public const string Scheme = "Bearer";
    public const string AuthServiceScheme = "AuthService";
    public const string IdentityServerScheme = "IdentityServer";
    public const string KeycloakScheme = "Keycloak";

    public const string KeycloakServiceName = "keycloak";
    public const string KeycloakRealm = "DevRealmDrivers";

    /// <summary>
    /// Мікросервіс (resource server) приймає JWT трьох видавців і валідує їх ЛОКАЛЬНО (підпис, issuer, audience, строк):
    /// <list type="bullet">
    /// <item>Auth Service (ASP.NET Identity) — симетричний ключ HS256, audience "stayhub-api";</item>
    /// <item>Duende IdentityServer — Authority (ключі з /.well-known/openid-configuration), audience = ApiResource;</item>
    /// <item>Keycloak — AddKeycloakJwtBearer (service discovery + OIDC discovery realm), audience = client resource server.</item>
    /// </list>
    /// resource = null — Gateway: валідує будь-яку audience (перевірка доступу — справа сервісу).
    /// </summary>
    public static IHostApplicationBuilder AddPlatformAuthentication(this IHostApplicationBuilder builder, ResourceServer? resource)
    {
        var config = builder.Configuration;
        var jwt = config.GetSection(JwtSettings.Section).Get<JwtSettings>() ?? new JwtSettings();
        builder.Services.Configure<JwtSettings>(config.GetSection(JwtSettings.Section));

        var identityServerAuthority = config["IdentityServer:Authority"];
        var keycloakConfigured = !string.IsNullOrEmpty(config[$"services:{KeycloakServiceName}:http:0"]);
        var keycloakIssuer = config["Keycloak:Issuer"];

        var auth = builder.Services.AddAuthentication(Scheme)
            .AddPolicyScheme(Scheme, "JWT (Auth Service / IdentityServer / Keycloak)", o =>
            {
                o.ForwardDefaultSelector = ctx =>
                {
                    var issuer = ReadIssuer(ctx);
                    if (issuer is null || issuer == jwt.Issuer) return AuthServiceScheme;
                    if (keycloakConfigured && issuer.Contains("/realms/", StringComparison.Ordinal)) return KeycloakScheme;
                    return identityServerAuthority is null ? AuthServiceScheme : IdentityServerScheme;
                };
            })
            // ---------- Ч. 1: Auth Service (ASP.NET Identity + JWT)
            .AddJwtBearer(AuthServiceScheme, o =>
            {
                o.MapInboundClaims = false;                                            // claims як у токені: sub, username, role
                o.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidIssuer = jwt.Issuer,
                    ValidAudience = jwt.Audience,
                    ValidateAudience = resource is not null,
                    IssuerSigningKey = string.IsNullOrEmpty(jwt.SecretKey) ? null : jwt.SigningKey,
                    ValidateIssuerSigningKey = true,
                    ValidateLifetime = true,
                    ClockSkew = TimeSpan.FromSeconds(30),
                    NameClaimType = "username",
                    RoleClaimType = "role"
                };
            });

        // ---------- Ч. 2: Duende IdentityServer (OAuth 2.0): ключі й issuer — з discovery document
        if (identityServerAuthority is not null)
            auth.AddJwtBearer(IdentityServerScheme, o =>
            {
                o.Authority = identityServerAuthority;
                o.RequireHttpsMetadata = false;                                        // розробка: IdentityServer по HTTP
                o.RefreshInterval = TimeSpan.FromSeconds(30);                          // невідомий kid (ротація ключа) → перечитати JWKS не пізніше ніж за 30 с
                o.MapInboundClaims = false;
                o.Audience = resource?.IdentityServerAudience;
                o.TokenValidationParameters.ValidateAudience = resource is not null;
                o.TokenValidationParameters.ValidTypes = ["at+jwt"];
                o.TokenValidationParameters.NameClaimType = "name";
                o.TokenValidationParameters.RoleClaimType = "role";
            });

        // ---------- Ч. 3: Keycloak (Aspire.Keycloak.Authentication): адреса Keycloak — через service discovery
        if (keycloakConfigured)
            auth.AddKeycloakJwtBearer(KeycloakServiceName, KeycloakRealm, KeycloakScheme, o =>
            {
                o.RequireHttpsMetadata = false;                                        // Keycloak у розробці — HTTP
                o.RefreshInterval = TimeSpan.FromSeconds(30);
                o.MapInboundClaims = false;
                o.Audience = resource?.KeycloakClientId;
                o.TokenValidationParameters.ValidateAudience = resource is not null;
                if (keycloakIssuer is not null) o.TokenValidationParameters.ValidIssuer = keycloakIssuer;
                o.TokenValidationParameters.NameClaimType = "preferred_username";
            });

        // ---------- Авторизація: [RequirePermission] (політики на льоту) + scope-політики IdentityServer
        builder.Services.TryAddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();
        builder.Services.AddSingleton<IAuthorizationHandler, PermissionAuthorizationHandler>();
        builder.Services.AddAuthorization(o =>
        {
            foreach (var scope in Scopes.Grants.Keys)                                  // [Authorize(Policy = "orders.read")]
                o.AddPolicy(scope, p => p.RequireAuthenticatedUser().RequireClaim("scope", scope));
        });
        return builder;
    }

    private static string? ReadIssuer(HttpContext ctx)
    {
        var header = ctx.Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return null;
        var token = header["Bearer ".Length..].Trim();
        var handler = new JwtSecurityTokenHandler();
        return handler.CanReadToken(token) ? handler.ReadJwtToken(token).Issuer : null;   // без валідації — лише вибір схеми
    }
}
