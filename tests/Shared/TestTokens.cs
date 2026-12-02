using System.IdentityModel.Tokens.Jwt;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using Microsoft.IdentityModel.Tokens;

namespace StayHub.Tests.Shared;

/// <summary>
/// Лаб. 09: JWT для тестів — підписані тим самим HS256-ключем, що й токени Auth Service (issuer stayhub-auth,
/// audience stayhub-api). Сервіси в тестах валідують їх як справжні (підпис, issuer, audience, строк дії).
/// </summary>
public static class TestTokens
{
    public const string Secret = "test-secret-key-for-stayhub-integration-tests-0123456789abcdef";
    public const string Issuer = "stayhub-auth";
    public const string Audience = "stayhub-api";

    public static string Create(string userName = "test-admin", string? email = "admin@stayhub.local", string[]? roles = null,
        IEnumerable<Claim>? extra = null, TimeSpan? lifetime = null, string secret = Secret, string issuer = Issuer, string audience = Audience)
    {
        var claims = new List<Claim>
        {
            new("sub", Guid.NewGuid().ToString()),
            new("username", userName),
            new("jti", Guid.NewGuid().ToString("N"))
        };
        if (email is not null) claims.Add(new Claim("email", email));
        claims.AddRange((roles ?? ["Admin"]).Select(r => new Claim("role", r)));
        if (extra is not null) claims.AddRange(extra);

        var now = DateTime.UtcNow;
        var expires = now + (lifetime ?? TimeSpan.FromMinutes(15));
        var token = new JwtSecurityToken(issuer, audience, claims, expires < now ? expires.AddMinutes(-1) : now, expires,
            new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret)), SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    public static string Admin() => Create();
    public static string ForRole(string role, string? email = null) => Create($"test-{role}", email ?? $"{role}@stayhub.local", [role]);

    public static HttpClient WithToken(this HttpClient client, string token)
    {
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    public static HttpClient AsAdmin(this HttpClient client) => client.WithToken(Admin());
}
