extern alias payments;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using StayHub.Security;
using StayHub.Tests.Shared;
using PaymentsProgram = payments::Program;

namespace StayHub.Auth.Tests;

/// <summary>[RequirePermission] + PermissionAuthorizationHandler: три формати токенів і матриця payments-api (лише admin).</summary>
public sealed class PermissionTests : IClassFixture<PermissionTests.Factory>
{
    private readonly Factory _factory;
    public PermissionTests(Factory factory) => _factory = factory;

    public sealed class Factory : WebApplicationFactory<PaymentsProgram>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("Jwt:SecretKey", TestTokens.Secret);
        }
    }

    /// <summary>Токен у форматі Keycloak (claim authorization.permissions від protocol mapper), підписаний тестовим ключем.</summary>
    private static string KeycloakStyle(string role, params (string Rs, string[] Scopes)[] permissions)
    {
        var json = JsonSerializer.Serialize(new { permissions = permissions.ToDictionary(p => p.Rs, p => p.Scopes) });
        return TestTokens.Create($"kc-{role}", roles: [], extra: [new Claim("authorization", json, "JSON")]);
    }

    public static TheoryData<string, HttpStatusCode, HttpStatusCode, HttpStatusCode> Matrix => new()
    {
        // роль Auth Service / Keycloak → GET /payments, POST /payments/process, POST /payments/refund
        { "admin", HttpStatusCode.OK, HttpStatusCode.Created, HttpStatusCode.NotFound },   // refund неіснуючого платежу — 404, але доступ є
        { "manager", HttpStatusCode.Forbidden, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden },
        { "user", HttpStatusCode.Forbidden, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden },
        { "guest", HttpStatusCode.Forbidden, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden }
    };

    [Theory]
    [MemberData(nameof(Matrix))]
    public async Task Payments_matrix_only_admin_has_access(string role, HttpStatusCode read, HttpStatusCode process, HttpStatusCode refund)
    {
        var client = _factory.CreateClient().WithToken(TestTokens.ForRole(role));
        Assert.Equal(read, (await client.GetAsync("/api/payments")).StatusCode);
        Assert.Equal(process, (await client.PostAsJsonAsync("/api/payments/process", new { bookingId = 1, amount = 100m })).StatusCode);
        Assert.Equal(refund, (await client.PostAsJsonAsync("/api/payments/refund", new { paymentId = Guid.NewGuid() })).StatusCode);
    }

    [Fact]
    public async Task No_token_is_401_not_403()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateClient().GetAsync("/api/payments")).StatusCode);
    }

    [Fact]
    public async Task Keycloak_permissions_claim_grants_exactly_listed_scopes()
    {
        var client = _factory.CreateClient().WithToken(KeycloakStyle("custom", ("payments-api", ["payments:read"])));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/payments")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/payments/process", new { bookingId = 1, amount = 10m })).StatusCode);
    }

    [Fact]
    public async Task Process_then_refund_and_double_refund_is_conflict()
    {
        var client = _factory.CreateClient().AsAdmin();
        var payment = await (await client.PostAsJsonAsync("/api/payments/process", new { bookingId = 7, amount = 1500m })).Content.ReadFromJsonAsync<JsonElement>();
        var id = payment.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/payments/refund", new { paymentId = id, reason = "test" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync("/api/payments/refund", new { paymentId = id })).StatusCode);
    }

    // ---------- Handler: розбір форматів claims (без HTTP)
    private static ClaimsPrincipal Principal(params Claim[] claims) => new(new ClaimsIdentity(claims, "test"));

    [Fact]
    public void Keycloak_RPT_array_format_is_supported()
    {
        const string rpt = """{"permissions":[{"rsname":"orders-api","scopes":["orders:read","orders:update","orders:approve"]},{"rsname":"products-api","scopes":["products:read"]}]}""";
        var perms = PermissionAuthorizationHandler.GetPermissions(Principal(new Claim("authorization", rpt)));
        Assert.Equal(["orders:approve", "orders:read", "orders:update", "products:read"], perms.Order());
        Assert.DoesNotContain(Permissions.OrdersDelete, perms);                         // manager: PUT так, DELETE — ні
    }

    [Fact]
    public void IdentityServer_scopes_map_to_permissions()
    {
        var perms = PermissionAuthorizationHandler.GetPermissions(Principal(new Claim("scope", "orders.read products.read")));
        Assert.Contains(Permissions.OrdersRead, perms);
        Assert.Contains(Permissions.ProductsRead, perms);
        Assert.DoesNotContain(Permissions.OrdersCreate, perms);
    }

    [Fact]
    public void IdentityServer_token_is_limited_by_scopes_even_for_Admin_role()
    {
        var perms = PermissionAuthorizationHandler.GetPermissions(Principal(new Claim("role", "Admin"), new Claim("scope", "orders.read")));
        Assert.Equal([Permissions.OrdersRead], perms);
    }

    [Theory]
    [InlineData("manager", "orders:update", true)]
    [InlineData("manager", "orders:delete", false)]
    [InlineData("user", "orders:create", true)]
    [InlineData("user", "payments:read", false)]
    [InlineData("guest", "products:read", true)]
    [InlineData("guest", "orders:read", false)]
    [InlineData("Admin", "payments:refund", true)]
    public void Role_matrix(string role, string permission, bool expected)
    {
        var perms = PermissionAuthorizationHandler.GetPermissions(Principal(new Claim("role", role)));
        Assert.Equal(expected, perms.Contains(permission));
    }
}
