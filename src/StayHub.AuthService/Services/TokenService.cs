using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using StayHub.AuthService.Data;
using StayHub.Security;

namespace StayHub.AuthService.Services;

public sealed record AccessToken(string Token, DateTime ExpiresAt);
public sealed record IssuedRefreshToken(string Token, DateTime ExpiresAt);

/// <summary>
/// Видача JWT: access (15 хв, HS256) з claims sub / username / email / role і refresh (7 днів, криптографічно
/// випадковий, у БД — хеш). Ротація: кожен refresh одноразовий — використаний відкликається й посилається на новий.
/// Повторне використання відкликаного токена (крадіжка) → відкликаються ВСІ активні токени користувача.
/// </summary>
public sealed class TokenService(
    ApplicationDbContext db, UserManager<ApplicationUser> users, IOptions<JwtSettings> options, TimeProvider clock, ILogger<TokenService> logger)
{
    private readonly JwtSettings _jwt = options.Value;

    public async Task<AccessToken> CreateAccessTokenAsync(ApplicationUser user)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var expires = now.AddMinutes(_jwt.AccessTokenMinutes);
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.Id),
            new("username", user.UserName!),
            new(JwtRegisteredClaimNames.Email, user.Email ?? ""),
            new("email_verified", user.EmailConfirmed ? "true" : "false", ClaimValueTypes.Boolean),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
            new(JwtRegisteredClaimNames.Iat, new DateTimeOffset(now).ToUnixTimeSeconds().ToString(), ClaimValueTypes.Integer64)
        };
        claims.AddRange((await users.GetRolesAsync(user)).Select(r => new Claim("role", r)));   // ролі в токені — без звернення до БД

        var token = new JwtSecurityToken(_jwt.Issuer, _jwt.Audience, claims, now, expires,
            new SigningCredentials(_jwt.SigningKey, SecurityAlgorithms.HmacSha256));
        return new AccessToken(new JwtSecurityTokenHandler().WriteToken(token), expires);
    }

    public async Task<IssuedRefreshToken> CreateRefreshTokenAsync(ApplicationUser user, string? ip)
    {
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64));
        var now = clock.GetUtcNow().UtcDateTime;
        var entity = new RefreshToken
        {
            UserId = user.Id, TokenHash = Hash(token), CreatedAt = now, CreatedByIp = ip,
            ExpiresAt = now.AddDays(_jwt.RefreshTokenDays)
        };
        db.RefreshTokens.Add(entity);
        await db.SaveChangesAsync();
        return new IssuedRefreshToken(token, entity.ExpiresAt);
    }

    /// <summary>Ротація: старий токен відкликається (ReplacedBy = новий), видається нова пара.</summary>
    public async Task<(ApplicationUser User, AccessToken Access, IssuedRefreshToken Refresh)?> RotateAsync(string refreshToken, string? ip)
    {
        var stored = await FindAsync(refreshToken);
        if (stored is null) return null;

        if (stored.IsRevoked)
        {
            // токен уже використано / відкликано — можлива крадіжка: відкликаємо всю «сім'ю» токенів користувача
            logger.LogWarning("Reuse of revoked refresh token {TokenId} for user {UserId} — revoking all tokens", stored.Id, stored.UserId);
            await RevokeAllAsync(stored.UserId, ip, "Attempted reuse of revoked token");
            return null;
        }
        if (stored.IsExpired) return null;

        var user = await users.FindByIdAsync(stored.UserId);
        if (user is null || !user.EmailConfirmed || await users.IsLockedOutAsync(user)) return null;

        var refresh = await CreateRefreshTokenAsync(user, ip);
        Revoke(stored, ip, "Replaced by new token", Hash(refresh.Token));
        await db.SaveChangesAsync();
        return (user, await CreateAccessTokenAsync(user), refresh);
    }

    public async Task<RefreshToken?> FindAsync(string refreshToken)
    {
        var hash = Hash(refreshToken);
        return await db.RefreshTokens.SingleOrDefaultAsync(t => t.TokenHash == hash);
    }

    public async Task<bool> RevokeAsync(RefreshToken token, string? ip, string reason)
    {
        if (!token.IsActive) return false;
        Revoke(token, ip, reason, null);
        await db.SaveChangesAsync();
        return true;
    }

    public async Task<int> RevokeAllAsync(string userId, string? ip, string reason)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var active = await db.RefreshTokens.Where(t => t.UserId == userId && t.RevokedAt == null && t.ExpiresAt > now).ToListAsync();
        foreach (var t in active) Revoke(t, ip, reason, null);
        await db.SaveChangesAsync();
        return active.Count;
    }

    private void Revoke(RefreshToken token, string? ip, string reason, string? replacedBy)
    {
        token.RevokedAt = clock.GetUtcNow().UtcDateTime;
        token.RevokedByIp = ip;
        token.ReasonRevoked = reason;
        token.ReplacedByTokenHash = replacedBy;
    }

    public static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
