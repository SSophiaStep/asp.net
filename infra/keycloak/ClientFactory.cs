using Pulumi;
using Pulumi.Keycloak.OpenId;

namespace StayHub.Keycloak.Infra;

/// <summary>
/// Factory pattern для clients: однакові безпечні налаштування для кожного типу flow, без копіювання 20 властивостей.
/// </summary>
public sealed class ClientFactory(Output<string> realmId)
{
    /// <summary>Authorization Code Flow. Public client (SPA / Swagger) — без секрету, обов'язковий PKCE S256.</summary>
    public Client AuthorizationCode(string clientId, string name, string[] redirectUris, string[] webOrigins, bool isPublic) =>
        new(clientId, new ClientArgs
        {
            RealmId = realmId,
            ClientId = clientId,
            Name = name,
            Enabled = true,
            AccessType = isPublic ? "PUBLIC" : "CONFIDENTIAL",
            StandardFlowEnabled = true,
            ImplicitFlowEnabled = false,
            DirectAccessGrantsEnabled = false,
            ServiceAccountsEnabled = false,
            PkceCodeChallengeMethod = "S256",
            ValidRedirectUris = redirectUris,
            ValidPostLogoutRedirectUris = ["+"],
            WebOrigins = webOrigins,
            FullScopeAllowed = true
        });

    /// <summary>Client Credentials Flow (service-to-service): лише service account, без користувача й без браузера.</summary>
    public Client ClientCredentials(string clientId, string name) =>
        new(clientId, new ClientArgs
        {
            RealmId = realmId,
            ClientId = clientId,
            Name = name,
            Enabled = true,
            AccessType = "CONFIDENTIAL",
            StandardFlowEnabled = false,
            DirectAccessGrantsEnabled = false,
            ServiceAccountsEnabled = true,
            FullScopeAllowed = true
        });

    /// <summary>
    /// Лише для розробки: Resource Owner Password (direct access grant) — щоб скриптом перевірити матрицю endpoint × роль.
    /// У production не використовується (OAuth 2.1 його прибирає).
    /// </summary>
    public Client DevPasswordClient(string clientId, string name) =>
        new(clientId, new ClientArgs
        {
            RealmId = realmId,
            ClientId = clientId,
            Name = name,
            Enabled = true,
            AccessType = "PUBLIC",
            StandardFlowEnabled = false,
            DirectAccessGrantsEnabled = true,
            FullScopeAllowed = true
        });

    /// <summary>Resource Server: confidential client з увімкненою Authorization (Authorization Services) і service account.</summary>
    public Client ResourceServer(ResourceServerSpec spec) =>
        new(spec.ClientId, new ClientArgs
        {
            RealmId = realmId,
            ClientId = spec.ClientId,
            Name = spec.Description,
            Enabled = true,
            AccessType = "CONFIDENTIAL",
            StandardFlowEnabled = false,
            DirectAccessGrantsEnabled = false,
            ServiceAccountsEnabled = true,                                   // обов'язково для Authorization Services
            Authorization = new Pulumi.Keycloak.OpenId.Inputs.ClientAuthorizationArgs
            {
                PolicyEnforcementMode = "ENFORCING",                         // Permission Evaluation: запит без permission — відмова
                DecisionStrategy = "AFFIRMATIVE",                            // достатньо однієї позитивної permission
                AllowRemoteResourceManagement = false,
                KeepDefaults = false
            }
        });
}

/// <summary>Extension methods: default scopes та audience / permissions mappers — однаково для всіх clients.</summary>
public static class ClientExtensions
{
    /// <summary>Default client scopes (потрапляють у токен без явного scope=...).</summary>
    public static Client WithDefaultScopes(this Client client, Output<string> realmId, params Input<string>[] scopes)
    {
        _ = new ClientDefaultScopes($"{client.GetResourceName()}-default-scopes", new ClientDefaultScopesArgs
        {
            RealmId = realmId,
            ClientId = client.Id,
            DefaultScopes = new InputList<string> { "profile", "email", "roles", "web-origins", "acr", "basic" }.Concat(scopes)
        });
        return client;
    }

    /// <summary>Audience mapper: aud = client id resource server'а — сервіс перевіряє Audience = свій client id.</summary>
    public static ClientScope WithAudience(this ClientScope scope, Output<string> realmId, ResourceServerSpec rs)
    {
        _ = new AudienceProtocolMapper($"{scope.GetResourceName()}-aud-{rs.ClientId}", new AudienceProtocolMapperArgs
        {
            RealmId = realmId,
            ClientScopeId = scope.Id,
            Name = $"audience-{rs.ClientId}",
            IncludedClientAudience = rs.ClientId,
            AddToAccessToken = true,
            AddToIdToken = false
        });
        return scope;
    }

    /// <summary>
    /// Protocol mapper claim permissions: client-ролі resource server'а (= його scopes, надані ролі через composite roles)
    /// → claim authorization.permissions.{client-id} = ["orders:read", ...] у кожному access token.
    /// </summary>
    public static ClientScope WithPermissions(this ClientScope scope, Output<string> realmId, ResourceServerSpec rs)
    {
        _ = new UserClientRoleProtocolMapper($"{scope.GetResourceName()}-perm-{rs.ClientId}", new UserClientRoleProtocolMapperArgs
        {
            RealmId = realmId,
            ClientScopeId = scope.Id,
            Name = $"permissions-{rs.ClientId}",
            ClientIdForRoleMappings = rs.ClientId,
            ClaimName = $"authorization.permissions.{rs.ClientId}",
            ClaimValueType = "String",
            Multivalued = true,
            AddToAccessToken = true,
            AddToIdToken = false,
            AddToUserinfo = false
        });
        return scope;
    }
}
