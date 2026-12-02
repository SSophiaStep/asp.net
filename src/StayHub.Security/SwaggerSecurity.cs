using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi.Models;
using Swashbuckle.AspNetCore.SwaggerGen;
using Swashbuckle.AspNetCore.SwaggerUI;

namespace StayHub.Security;

/// <summary>
/// Swagger UI: кнопка Authorize — (1) Bearer: вставити access token (Auth Service / Keycloak / IdentityServer);
/// (2) OAuth2 Authorization Code + PKCE через IdentityServer (public client "swagger", без секрету).
/// </summary>
public static class SwaggerSecurity
{
    public const string SwaggerClientId = "swagger";

    public static void AddPlatformSecurity(this SwaggerGenOptions o, IConfiguration config)
    {
        o.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http, Scheme = "bearer", BearerFormat = "JWT",
            Description = "Access token: POST /auth/login (Auth Service), Keycloak або IdentityServer"
        });
        var requirement = new OpenApiSecurityRequirement
        {
            [new OpenApiSecurityScheme { Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" } }] = []
        };

        if (config["IdentityServer:Authority"] is { } authority)
        {
            o.AddSecurityDefinition("IdentityServer", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.OAuth2,
                Description = "Authorization Code + PKCE (Duende IdentityServer, client \"swagger\")",
                Flows = new OpenApiOAuthFlows
                {
                    AuthorizationCode = new OpenApiOAuthFlow
                    {
                        AuthorizationUrl = new Uri($"{authority.TrimEnd('/')}/connect/authorize"),
                        TokenUrl = new Uri($"{authority.TrimEnd('/')}/connect/token"),
                        Scopes = Scopes.Grants.Keys.Concat(["openid", "profile", "roles"]).ToDictionary(s => s, s => s)
                    }
                }
            });
            requirement[new OpenApiSecurityScheme { Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "IdentityServer" } }] = [];
        }
        o.AddSecurityRequirement(requirement);
    }

    public static void UsePlatformOAuth(this SwaggerUIOptions o, IConfiguration config, string title)
    {
        o.DocumentTitle = title;
        if (config["IdentityServer:Authority"] is null) return;
        o.OAuthClientId(SwaggerClientId);
        o.OAuthUsePkce();                                        // public client: code_challenge (S256), без client_secret
        o.OAuthScopes([.. Scopes.Grants.Keys, "openid", "profile", "roles"]);
    }
}
