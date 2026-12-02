using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace StayHub.AuthService.Data;

/// <summary>Під час старту: міграції IdentityDb, ролі User і Admin, обліковий запис адміністратора (з конфігурації).</summary>
public static class IdentitySeeder
{
    public static async Task InitializeAsync(IServiceProvider services, IConfiguration config, ILogger logger)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        if (db.Database.IsRelational()) await db.Database.MigrateAsync();
        else await db.Database.EnsureCreatedAsync();

        var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        foreach (var role in Roles.All)
            if (!await roleManager.RoleExistsAsync(role))
            {
                await roleManager.CreateAsync(new IdentityRole(role));
                logger.LogInformation("Role {Role} created", role);
            }

        // Адміністратор: Admin:Email / Admin:Password (параметр-секрет AppHost або user secrets), не в репозиторії
        var email = config["Admin:Email"];
        var password = config["Admin:Password"];
        if (string.IsNullOrEmpty(email) || string.IsNullOrEmpty(password)) return;

        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var admin = await users.FindByEmailAsync(email);
        if (admin is null)
        {
            admin = new ApplicationUser { UserName = config["Admin:UserName"] ?? "admin", Email = email, EmailConfirmed = true, FirstName = "Platform", LastName = "Admin" };
            var result = await users.CreateAsync(admin, password);
            if (!result.Succeeded)
            {
                logger.LogWarning("Admin user not created: {Errors}", string.Join("; ", result.Errors.Select(e => e.Description)));
                return;
            }
            logger.LogInformation("Admin user {Email} created", email);
        }
        foreach (var role in Roles.All)
            if (!await users.IsInRoleAsync(admin, role)) await users.AddToRoleAsync(admin, role);
    }
}
