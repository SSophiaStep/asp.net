using Pulumi;
using Pulumi.Keycloak;
using Pulumi.Keycloak.Inputs;
using Pulumi.Keycloak.OpenId;
using Pulumi.Keycloak.OpenId.Inputs;
using StayHub.Keycloak.Infra;

// =====================================================================
// Лаб. 09, Ч. 3 — Keycloak як код (Pulumi.Keycloak). Provider: keycloak:url / clientId / username / password (стек dev).
//   Realm DevRealmDrivers
//   ├─ Resource Servers: orders-api, products-api, payments-api (+ reviews-api) — scopes = permissions (таблиця 6)
//   ├─ Realm roles admin / manager / user / guest — composite з client-ролей = матриця (таблиця 7)
//   ├─ Authorization Services: resource + scopes + role policies + scope permissions (Permission Policies)
//   ├─ Client scope stayhub-permissions: audience mappers + mapper claim authorization.permissions
//   ├─ Clients (ClientFactory): orders.postman / orders.swagger (Authorization Code), aggregator (Client Credentials)
//   └─ Users: alice.admin, john.manager, bob.user, gina.guest (тимчасовий пароль, email підтверджено)
// =====================================================================
return await Deployment.RunAsync(() =>
{
    var config = new Pulumi.Config("stayhub");
    var keycloakConfig = new Pulumi.Config("keycloak");
    var keycloakUrl = keycloakConfig.Get("url") ?? "http://localhost:8080";
    var testPassword = config.RequireSecret("testUserPassword");
    var temporaryPasswords = config.GetBoolean("temporaryPasswords") ?? true;
    var swaggerOrigins = (config.Get("swaggerOrigins") ?? "http://localhost:5080;http://localhost:5090;http://localhost:5110")
        .Split(';', StringSplitOptions.RemoveEmptyEntries);
    const string realmName = "DevRealmDrivers";

    // ---------- Realm
    var realm = new Realm("dev-realm", new RealmArgs
    {
        RealmName = realmName,
        DisplayName = "StayHub — DevRealmDrivers",
        Enabled = true,
        RegistrationAllowed = true,
        ResetPasswordAllowed = true,
        RememberMe = true,
        LoginWithEmailAllowed = true,
        VerifyEmail = false,
        LoginTheme = "keycloak",
        AccountTheme = "keycloak.v3",
        AdminTheme = "keycloak.v2",
        EmailTheme = "keycloak",
        SslRequired = "external",
        AccessTokenLifespan = "15m",
        SsoSessionIdleTimeout = "30m",
        PasswordPolicy = "length(8) and upperCase(1) and lowerCase(1) and digits(1)"
    });
    var realmId = realm.Id;
    var clients = new ClientFactory(realmId);

    // ---------- Resource Servers: client з Authorization + client-ролі (одна на scope) + authorization scopes + resource
    var rsClients = new Dictionary<ResourceServerSpec, Client>();
    var clientRoles = new Dictionary<(ResourceServerSpec, string), Role>();
    var authzScopes = new Dictionary<(ResourceServerSpec, string), ClientAuthorizationScope>();
    var resources = new Dictionary<ResourceServerSpec, ClientAuthorizationResource>();
    foreach (var rs in Matrix.ResourceServers)
    {
        var client = clients.ResourceServer(rs);
        rsClients[rs] = client;
        foreach (var scope in rs.Scopes)
        {
            clientRoles[(rs, scope)] = new Role($"{rs.ClientId}-role-{scope.Replace(':', '-')}", new RoleArgs
            {
                RealmId = realmId, ClientId = client.Id, Name = scope, Description = $"Permission {scope} on {rs.ClientId}"
            });
            authzScopes[(rs, scope)] = new ClientAuthorizationScope($"{rs.ClientId}-scope-{scope.Replace(':', '-')}", new ClientAuthorizationScopeArgs
            {
                RealmId = realmId, ResourceServerId = client.ResourceServerId, Name = scope
            });
        }
        resources[rs] = new ClientAuthorizationResource($"{rs.ClientId}-resource", new ClientAuthorizationResourceArgs
        {
            RealmId = realmId,
            ResourceServerId = client.ResourceServerId,
            Name = rs.Resource,
            DisplayName = rs.Description,
            Uris = [$"/api/{rs.Resource}/*"],
            Scopes = rs.Scopes.Select(s => (Input<string>)authzScopes[(rs, s)].Name).ToList()
        });
    }

    // ---------- Realm-ролі: composite з client-ролей за матрицею (групування дозволів через composite roles)
    var realmRoles = new Dictionary<string, Role>();
    foreach (var roleName in Matrix.Roles)
    {
        var grants = Matrix.Grants[roleName];
        realmRoles[roleName] = new Role($"realm-role-{roleName}", new RoleArgs
        {
            RealmId = realmId,
            Name = roleName,
            Description = $"StayHub role {roleName}",
            CompositeRoles = grants.SelectMany(g => g.Value.Select(scope => clientRoles[(g.Key, scope)].Id)).ToList()
        });
    }

    // ---------- Permission Policies (Authorization Services): role policy + scope permission для кожної пари роль × resource server
    foreach (var roleName in Matrix.Roles)
        foreach (var (rs, scopes) in Matrix.Grants[roleName])
        {
            var client = rsClients[rs];
            var policy = new ClientRolePolicy($"{rs.ClientId}-policy-{roleName}", new ClientRolePolicyArgs
            {
                RealmId = realmId,
                ResourceServerId = client.ResourceServerId,
                Name = $"role-{roleName}",
                Type = "role",
                Logic = "POSITIVE",
                DecisionStrategy = "UNANIMOUS",
                Roles = [new ClientRolePolicyRoleArgs { Id = realmRoles[roleName].Id, Required = true }]
            });
            _ = new ClientAuthorizationPermission($"{rs.ClientId}-permission-{roleName}", new ClientAuthorizationPermissionArgs
            {
                RealmId = realmId,
                ResourceServerId = client.ResourceServerId,
                Name = $"{roleName}: {string.Join(", ", scopes)}",
                Type = "scope",
                DecisionStrategy = "AFFIRMATIVE",
                Resources = [resources[rs].Id],
                Scopes = scopes.Select(s => (Input<string>)authzScopes[(rs, s)].Id).ToList(),
                Policies = [policy.Id]
            });
        }

    // ---------- Client scope: audiences + claim authorization.permissions (mapper) — default для всіх app-clients
    var permissionsScope = new ClientScope("stayhub-permissions", new ClientScopeArgs
    {
        RealmId = realmId,
        Name = "stayhub-permissions",
        Description = "Audiences of StayHub resource servers + authorization.permissions claim",
        IncludeInTokenScope = true
    });
    foreach (var rs in Matrix.ResourceServers)
        permissionsScope.WithAudience(realmId, rs).WithPermissions(realmId, rs);

    // ---------- Clients (factory) + default scopes (extension methods)
    var postman = clients.AuthorizationCode("orders.postman", "Postman (Authorization Code)",
            ["https://oauth.pstmn.io/v1/callback", "https://oauth.pstmn.io/v1/browser-callback"], ["+"], isPublic: false)
        .WithDefaultScopes(realmId, permissionsScope.Name);
    var swagger = clients.AuthorizationCode("orders.swagger", "Swagger UI (Authorization Code + PKCE)",
            swaggerOrigins.Select(o => $"{o}/swagger/oauth2-redirect.html").ToArray(), swaggerOrigins, isPublic: true)
        .WithDefaultScopes(realmId, permissionsScope.Name);
    var aggregator = clients.ClientCredentials("aggregator", "StayHub Aggregator (Client Credentials)")
        .WithDefaultScopes(realmId, permissionsScope.Name);
    var devCli = clients.DevPasswordClient("stayhub.dev-cli", "DEV ONLY: password grant for matrix tests")
        .WithDefaultScopes(realmId, permissionsScope.Name);

    // Service account aggregator: лише читання (client-ролі resource servers)
    foreach (var (rs, scope) in new[] { (Matrix.Orders, "orders:read"), (Matrix.Products, "products:read"), (Matrix.Reviews, "reviews:read") })
        _ = new ClientServiceAccountRole($"aggregator-sa-{scope.Replace(':', '-')}", new ClientServiceAccountRoleArgs
        {
            RealmId = realmId,
            ServiceAccountUserId = aggregator.ServiceAccountUserId,
            ClientId = rsClients[rs].Id,
            Role = clientRoles[(rs, scope)].Name
        });

    // ---------- Тестові користувачі: по одному на роль, тимчасовий пароль, email підтверджено
    foreach (var u in Matrix.Users)
    {
        var user = new User($"user-{u.UserName}", new UserArgs
        {
            RealmId = realmId,
            Username = u.UserName,
            Email = $"{u.UserName}@stayhub.local",
            EmailVerified = true,
            FirstName = u.FirstName,
            LastName = u.LastName,
            Enabled = true,
            InitialPassword = new UserInitialPasswordArgs { Value = testPassword, Temporary = temporaryPasswords }
        });
        _ = new UserRoles($"user-{u.UserName}-roles", new UserRolesArgs
        {
            RealmId = realmId,
            UserId = user.Id,
            RoleIds = [realmRoles[u.Role].Id],
            Exhaustive = false                                         // не чіпати default-roles-devrealmdrivers
        });
    }

    // ---------- Outputs
    var appClients = new[] { postman, swagger, aggregator, devCli };
    return new Dictionary<string, object?>
    {
        ["RealmUrl"] = Output.Format($"{keycloakUrl}/realms/{realm.RealmName}"),
        ["AdminConsoleUrl"] = Output.Format($"{keycloakUrl}/admin/master/console/#/{realm.RealmName}"),
        ["TokenEndpoint"] = Output.Format($"{keycloakUrl}/realms/{realm.RealmName}/protocol/openid-connect/token"),
        ["ClientIds"] = Output.All(appClients.Concat(rsClients.Values).Select(c => c.ClientId)),
        ["ClientSecrets"] = Output.CreateSecret(Output.Tuple(postman.ClientSecret, aggregator.ClientSecret)
            .Apply(t => new Dictionary<string, string> { ["orders.postman"] = t.Item1, ["aggregator"] = t.Item2 })),
        ["ResourceServers"] = Matrix.ResourceServers.Select(r => r.ClientId).ToArray(),
        ["Users"] = Matrix.Users.Select(u => $"{u.UserName} ({u.Role})").ToArray()
    };
});
