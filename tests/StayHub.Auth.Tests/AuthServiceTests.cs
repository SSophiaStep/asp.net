extern alias auth;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using StayHub.Tests.Shared;
using AuthProgram = auth::Program;
using MockEmailSender = auth::StayHub.AuthService.Services.MockEmailSender;

namespace StayHub.Auth.Tests;

/// <summary>Auth Service (Ч. 1) через WebApplicationFactory: Identity на InMemory-базі, справжні JWT і refresh cookie.</summary>
public sealed class AuthServiceTests : IClassFixture<AuthServiceTests.Factory>
{
    public const string AdminEmail = "admin@stayhub.local";
    public const string AdminPassword = "Admin#Pass123";
    private readonly Factory _factory;

    public AuthServiceTests(Factory factory) => _factory = factory;

    public sealed class Factory : WebApplicationFactory<AuthProgram>
    {
        private readonly string _db = $"identity-{Guid.NewGuid():N}";

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");                            // /dev/emails (mock email)
            builder.UseSetting("Jwt:SecretKey", TestTokens.Secret);
            builder.UseSetting("Admin:Email", AdminEmail);
            builder.UseSetting("Admin:Password", AdminPassword);
            builder.UseSetting("InMemoryDbName", _db);
        }

        /// <summary>Cookies (refresh token) зберігаються між запитами, як у браузері.</summary>
        public HttpClient Browser() => CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true, BaseAddress = new Uri("https://localhost") });

        public MockEmailSender Mail => Services.GetRequiredService<MockEmailSender>();
    }

    private static string NewName() => $"u{Guid.NewGuid():N}"[..12];

    private async Task<(string UserName, string Email, string Password, string UserId)> RegisterConfirmedAsync(HttpClient client)
    {
        var name = NewName();
        var email = $"{name}@test.local";
        const string password = "Str0ng#Pass";
        var register = await client.PostAsJsonAsync("/auth/register", new { userName = name, email, password });
        Assert.Equal(HttpStatusCode.Created, register.StatusCode);
        var userId = (await register.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;

        var token = ExtractToken(_factory.Mail.Outbox.Last(m => m.To == email && m.Subject.Contains("confirm")).Link!);
        var verify = await client.PostAsJsonAsync("/auth/verify-email", new { userId, token });
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);
        return (name, email, password, userId);
    }

    private static string ExtractToken(string link) =>
        Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(new Uri(link).Query)["token"]!;

    private static async Task<string> AccessTokenAsync(HttpResponseMessage login) =>
        (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;

    [Fact]
    public async Task Register_assigns_User_role_and_login_is_blocked_until_email_confirmed()
    {
        var client = _factory.Browser();
        var name = NewName();
        var register = await client.PostAsJsonAsync("/auth/register", new { userName = name, email = $"{name}@test.local", password = "Str0ng#Pass" });
        Assert.Equal(HttpStatusCode.Created, register.StatusCode);
        var body = await register.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("User", body.GetProperty("roles")[0].GetString());
        Assert.False(body.GetProperty("emailConfirmed").GetBoolean());

        var login = await client.PostAsJsonAsync("/auth/login", new { login = name, password = "Str0ng#Pass" });
        Assert.Equal(HttpStatusCode.Forbidden, login.StatusCode);                      // email не підтверджено
    }

    [Fact]
    public async Task Weak_password_is_rejected_by_password_policy()
    {
        var response = await _factory.CreateClient().PostAsJsonAsync("/auth/register", new { userName = NewName(), email = $"{NewName()}@t.local", password = "weak" });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Login_returns_15_minute_access_token_with_sub_username_roles_and_HttpOnly_refresh_cookie()
    {
        var client = _factory.Browser();
        var user = await RegisterConfirmedAsync(client);

        var login = await client.PostAsJsonAsync("/auth/login", new { login = user.Email, password = user.Password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);

        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(await AccessTokenAsync(login));
        Assert.Equal(user.UserId, jwt.Subject);
        Assert.Equal(user.UserName, jwt.Claims.Single(c => c.Type == "username").Value);
        Assert.Contains(jwt.Claims, c => c.Type == "role" && c.Value == "User");
        Assert.InRange((jwt.ValidTo - jwt.ValidFrom).TotalMinutes, 14.9, 15.1);

        var cookie = login.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("stayhub_refresh="));
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/auth", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
        var expires = DateTime.Parse(cookie.Split(';').Single(p => p.Trim().StartsWith("expires=", StringComparison.OrdinalIgnoreCase)).Split('=')[1]);
        Assert.InRange((expires.ToUniversalTime() - DateTime.UtcNow).TotalDays, 6.9, 7.1);           // refresh — 7 днів
    }

    [Fact]
    public async Task Refresh_rotates_token_and_reuse_of_old_token_revokes_all_sessions()
    {
        var client = _factory.Browser();
        var user = await RegisterConfirmedAsync(client);
        var login = await client.PostAsJsonAsync("/auth/login", new { login = user.UserName, password = user.Password });
        var oldRefresh = login.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("stayhub_refresh=")).Split(';')[0]["stayhub_refresh=".Length..];
        oldRefresh = Uri.UnescapeDataString(oldRefresh);

        var refreshed = await client.PostAsJsonAsync("/auth/refresh-token", new { });               // cookie
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
        var access = await AccessTokenAsync(refreshed);

        // старий refresh вже відкликано (rotation) → 401, і всі активні токени користувача відкликаються (виявлення крадіжки)
        var reuse = await _factory.CreateClient().PostAsJsonAsync("/auth/refresh-token", new { refreshToken = oldRefresh });
        Assert.Equal(HttpStatusCode.Unauthorized, reuse.StatusCode);
        var afterReuse = await client.PostAsJsonAsync("/auth/refresh-token", new { });
        Assert.Equal(HttpStatusCode.Unauthorized, afterReuse.StatusCode);

        var history = _factory.CreateClient().WithToken(access);
        var tokens = await history.GetFromJsonAsync<JsonElement>($"/users/{user.UserId}/refresh-tokens");
        Assert.All(tokens.EnumerateArray(), t => Assert.False(t.GetProperty("isActive").GetBoolean()));
        Assert.Contains(tokens.EnumerateArray(), t => t.GetProperty("rotated").GetBoolean());
    }

    [Fact]
    public async Task Logout_revokes_refresh_token_and_requires_authentication()
    {
        var client = _factory.Browser();
        var user = await RegisterConfirmedAsync(client);
        var login = await client.PostAsJsonAsync("/auth/login", new { login = user.UserName, password = user.Password });

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync("/auth/logout", null)).StatusCode);   // без access token

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await AccessTokenAsync(login));
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/auth/logout", null)).StatusCode);
        client.DefaultRequestHeaders.Authorization = null;
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/auth/refresh-token", new { })).StatusCode);
    }

    [Fact]
    public async Task Revoke_token_revokes_own_refresh_token()
    {
        var client = _factory.Browser();
        var user = await RegisterConfirmedAsync(client);
        var login = await client.PostAsJsonAsync("/auth/login", new { login = user.UserName, password = user.Password });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await AccessTokenAsync(login));

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync("/auth/revoke-token", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/auth/refresh-token", new { })).StatusCode);
    }

    [Fact]
    public async Task Password_reset_token_is_single_use_and_revokes_refresh_tokens()
    {
        var client = _factory.Browser();
        var user = await RegisterConfirmedAsync(client);
        await client.PostAsJsonAsync("/auth/login", new { login = user.UserName, password = user.Password });

        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsJsonAsync("/auth/forgot-password", new { email = user.Email })).StatusCode);
        var token = ExtractToken(_factory.Mail.Outbox.Last(m => m.To == user.Email && m.Subject.Contains("reset")).Link!);

        var reset = await client.PostAsJsonAsync("/auth/reset-password", new { email = user.Email, token, newPassword = "N3w#Password" });
        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        Assert.Equal(1, (await reset.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("revokedRefreshTokens").GetInt32());

        var again = await client.PostAsJsonAsync("/auth/reset-password", new { email = user.Email, token, newPassword = "An0ther#Pass" });
        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);                        // одноразовий
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/auth/refresh-token", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/auth/login", new { login = user.UserName, password = "N3w#Password" })).StatusCode);
    }

    [Fact]
    public async Task Change_password_checks_current_password()
    {
        var client = _factory.Browser();
        var user = await RegisterConfirmedAsync(client);
        var login = await client.PostAsJsonAsync("/auth/login", new { login = user.UserName, password = user.Password });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await AccessTokenAsync(login));

        Assert.Equal(HttpStatusCode.BadRequest,
            (await client.PostAsJsonAsync("/auth/change-password", new { currentPassword = "Wrong#Pass1", newPassword = "N3w#Password" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await client.PostAsJsonAsync("/auth/change-password", new { currentPassword = user.Password, newPassword = "N3w#Password" })).StatusCode);
    }

    [Fact]
    public async Task Five_failed_logins_lock_the_account()
    {
        var client = _factory.Browser();
        var user = await RegisterConfirmedAsync(client);
        for (var i = 0; i < 5; i++)
            await client.PostAsJsonAsync("/auth/login", new { login = user.UserName, password = "Wrong#Pass1" });

        var locked = await client.PostAsJsonAsync("/auth/login", new { login = user.UserName, password = user.Password });
        Assert.Equal(HttpStatusCode.Locked, locked.StatusCode);
    }

    [Fact]
    public async Task Users_endpoints_admin_owner_and_anonymous_rules()
    {
        var client = _factory.Browser();
        var user = await RegisterConfirmedAsync(client);
        var other = await RegisterConfirmedAsync(_factory.Browser());
        var userToken = await AccessTokenAsync(await client.PostAsJsonAsync("/auth/login", new { login = user.UserName, password = user.Password }));
        var adminToken = await AccessTokenAsync(await _factory.CreateClient().PostAsJsonAsync("/auth/login", new { login = AdminEmail, password = AdminPassword }));

        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateClient().GetAsync("/users")).StatusCode);
        var asUser = _factory.CreateClient().WithToken(userToken);
        Assert.Equal(HttpStatusCode.Forbidden, (await asUser.GetAsync("/users")).StatusCode);                     // [Authorize(Roles="Admin")]
        Assert.Equal(HttpStatusCode.OK, (await asUser.GetAsync($"/users/{user.UserId}")).StatusCode);             // owner
        Assert.Equal(HttpStatusCode.Forbidden, (await asUser.GetAsync($"/users/{other.UserId}")).StatusCode);     // чужий
        Assert.Equal(HttpStatusCode.Forbidden, (await asUser.PostAsJsonAsync($"/users/{other.UserId}/roles", new { role = "Admin" })).StatusCode);

        var asAdmin = _factory.CreateClient().WithToken(adminToken);
        Assert.Equal(HttpStatusCode.OK, (await asAdmin.GetAsync("/users")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await asAdmin.PostAsJsonAsync($"/users/{other.UserId}/roles", new { role = "Admin" })).StatusCode);
        var roles = await asUser.GetFromJsonAsync<string[]>($"/users/{other.UserId}/roles");                    // Authenticated
        Assert.Contains("Admin", roles!);
        Assert.Equal(HttpStatusCode.NoContent, (await asAdmin.DeleteAsync($"/users/{other.UserId}/roles/Admin")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await asAdmin.DeleteAsync($"/users/{other.UserId}")).StatusCode);
    }

    [Fact]
    public async Task Admin_and_User_roles_are_seeded_and_admin_token_contains_both_roles()
    {
        var login = await _factory.CreateClient().PostAsJsonAsync("/auth/login", new { login = AdminEmail, password = AdminPassword });
        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(await AccessTokenAsync(login));
        Assert.Equal(["Admin", "User"], jwt.Claims.Where(c => c.Type == "role").Select(c => c.Value).Order());
    }

    [Fact]
    public async Task Token_signed_with_another_key_or_expired_is_rejected()
    {
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await _factory.CreateClient().WithToken(TestTokens.Create(secret: "another-secret-key-another-secret-key-0123456789")).GetAsync("/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await _factory.CreateClient().WithToken(TestTokens.Create(lifetime: TimeSpan.FromMinutes(-5))).GetAsync("/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _factory.CreateClient().WithToken(TestTokens.Admin()).GetAsync("/auth/me")).StatusCode);
    }
}
