using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace StayHub.AuthService.Data;

/// <summary>Користувач платформи (таблиця AspNetUsers) з профілем.</summary>
public class ApplicationUser : IdentityUser
{
    public string? FirstName { get; set; }
    public string? LastName { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public List<RefreshToken> RefreshTokens { get; set; } = [];
}

/// <summary>
/// Refresh token (7 днів) — власна таблиця RefreshTokens: дати створення/закінчення, відкликання, ланцюжок ротації.
/// У БД зберігається лише SHA-256 хеш токена: витік таблиці не дає робочих токенів.
/// </summary>
public class RefreshToken
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string UserId { get; set; } = "";
    public string TokenHash { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public string? CreatedByIp { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime? RevokedAt { get; set; }
    public string? RevokedByIp { get; set; }
    public string? ReasonRevoked { get; set; }
    public string? ReplacedByTokenHash { get; set; }

    public bool IsExpired => DateTime.UtcNow >= ExpiresAt;
    public bool IsRevoked => RevokedAt is not null;
    public bool IsActive => !IsRevoked && !IsExpired;
}

/// <summary>IdentityDbContext: стандартні таблиці AspNetUsers / AspNetRoles / AspNetUserRoles / ... + RefreshTokens.</summary>
public class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : IdentityDbContext<ApplicationUser>(options)
{
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.Entity<ApplicationUser>(u =>
        {
            u.Property(x => x.FirstName).HasMaxLength(100);
            u.Property(x => x.LastName).HasMaxLength(100);
        });
        builder.Entity<RefreshToken>(t =>
        {
            t.ToTable("RefreshTokens");
            t.HasKey(x => x.Id);
            t.Property(x => x.TokenHash).HasMaxLength(64).IsRequired();
            t.HasIndex(x => x.TokenHash).IsUnique();
            t.Property(x => x.ReplacedByTokenHash).HasMaxLength(64);
            t.Property(x => x.CreatedByIp).HasMaxLength(64);
            t.Property(x => x.RevokedByIp).HasMaxLength(64);
            t.Property(x => x.ReasonRevoked).HasMaxLength(200);
            t.HasOne<ApplicationUser>().WithMany(u => u.RefreshTokens).HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}

public static class Roles
{
    public const string User = "User";
    public const string Admin = "Admin";
    public static readonly string[] All = [User, Admin];
}
