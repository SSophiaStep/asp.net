using Duende.IdentityServer;
using Duende.IdentityServer.Models;
using StayHub.Security;

namespace StayHub.IdentityServer;

/// <summary>
/// Конфігурація IdentityServer, яка під час старту записується в ConfigurationDbContext (таблиці Clients, ApiResources,
/// ApiScopes, IdentityResources). Секрети клієнтів — з конфігурації (параметри-секрети AppHost), не з коду.
/// </summary>
public static class Config
{
    public const string RolesScope = "roles";

    public static IEnumerable<IdentityResource> IdentityResources =>
    [
        new IdentityResources.OpenId(),
        new IdentityResources.Profile(),
        new IdentityResource(RolesScope, "User roles", ["role"])
    ];

    /// <summary>Гранульовані scopes: окремий дозвіл на читання і на зміну кожного API (fine-grained, а не «все або нічого»).</summary>
    public static IEnumerable<ApiScope> ApiScopes =>
    [
        new(Scopes.OrdersRead, "Read bookings (orders)"),
        new(Scopes.OrdersWrite, "Create / update / approve / delete bookings"),
        new(Scopes.ProductsRead, "Read hotel catalog (products)"),
        new(Scopes.ProductsWrite, "Manage hotel catalog"),
        new(Scopes.ReviewsRead, "Read reviews"),
        new(Scopes.ReviewsWrite, "Write reviews"),
        new(Scopes.PaymentsRead, "Read payments"),
        new(Scopes.PaymentsWrite, "Process / refund payments")
    ];

    /// <summary>ApiResource на кожен мікросервіс: ім'я ресурсу = audience (aud) у токені, який перевіряє сервіс.</summary>
    public static IEnumerable<ApiResource> ApiResources =>
    [
        Api(ResourceServer.Orders, "Bookings API (orders)", Scopes.OrdersRead, Scopes.OrdersWrite),
        Api(ResourceServer.Products, "Catalog API (products)", Scopes.ProductsRead, Scopes.ProductsWrite),
        Api(ResourceServer.Reviews, "Reviews API", Scopes.ReviewsRead, Scopes.ReviewsWrite),
        Api(ResourceServer.Payments, "Payments API", Scopes.PaymentsRead, Scopes.PaymentsWrite)
    ];

    private static ApiResource Api(ResourceServer rs, string displayName, params string[] scopes) =>
        new(rs.IdentityServerAudience, displayName) { Scopes = scopes, UserClaims = ["role", "name", "email"] };

    private static readonly string[] AllApiScopes = ApiScopes.Select(s => s.Name).ToArray();

    public static IEnumerable<Client> Clients(IConfiguration config)
    {
        var swaggerOrigins = (config["Clients:Swagger:Origins"] ?? "http://localhost:5080;http://localhost:5090;http://localhost:5100;http://localhost:5110;http://localhost:5200")
            .Split(';', StringSplitOptions.RemoveEmptyEntries);

        return
        [
            // Postman — Authorization Code (confidential: ідентифікується секретом)
            new Client
            {
                ClientId = "postman",
                ClientName = "Postman (Authorization Code)",
                AllowedGrantTypes = GrantTypes.Code,
                ClientSecrets = { new Secret(Required(config, "Clients:Postman:Secret").Sha256()) },
                RequirePkce = false,                                   // confidential client; PKCE обов'язковий для public (swagger)
                RedirectUris = { "https://oauth.pstmn.io/v1/callback", "https://oauth.pstmn.io/v1/browser-callback" },
                AllowedScopes = [IdentityServerConstants.StandardScopes.OpenId, IdentityServerConstants.StandardScopes.Profile, RolesScope, .. AllApiScopes],
                AllowOfflineAccess = true,                             // refresh token (scope offline_access)
                AccessTokenLifetime = 900
            },
            // Aggregator — Client Credentials (service-to-service): токен без sub, лише ідентичність сервісу
            new Client
            {
                ClientId = "aggregator_service",
                ClientName = "StayHub Aggregator (Client Credentials)",
                AllowedGrantTypes = GrantTypes.ClientCredentials,
                ClientSecrets = { new Secret(Required(config, "Clients:Aggregator:Secret").Sha256()) },
                AllowedScopes = { Scopes.OrdersRead, Scopes.ProductsRead, Scopes.ReviewsRead },
                AccessTokenLifetime = 900
            },
            // Swagger UI — public client: без секрету, PKCE обов'язковий
            new Client
            {
                ClientId = "swagger",
                ClientName = "Swagger UI (Authorization Code + PKCE)",
                AllowedGrantTypes = GrantTypes.Code,
                RequirePkce = true,
                RequireClientSecret = false,
                RequireConsent = false,
                RedirectUris = swaggerOrigins.Select(o => $"{o}/swagger/oauth2-redirect.html").ToList(),
                AllowedCorsOrigins = swaggerOrigins,
                AllowedScopes = [IdentityServerConstants.StandardScopes.OpenId, IdentityServerConstants.StandardScopes.Profile, RolesScope, .. AllApiScopes],
                AccessTokenLifetime = 900
            }
        ];
    }

    private static string Required(IConfiguration config, string key) =>
        config[key] is { Length: > 0 } value ? value
            : throw new InvalidOperationException($"{key} is not configured (AppHost parameter / user secrets).");
}
