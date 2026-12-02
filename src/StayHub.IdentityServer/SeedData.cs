using System.Security.Claims;
using Duende.IdentityModel;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Mappers;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using StayHub.IdentityServer.Data;
using StayHub.IdentityServer.Models;

namespace StayHub.IdentityServer;

/// <summary>
/// Під час старту: міграції трьох контекстів, синхронізація Config → ConfigurationDb (clients / resources / scopes),
/// ролі User / Admin і демо-користувачі alice (Admin) та bob (User). Пароль демо-користувачів — з конфігурації.
/// </summary>
public static class SeedData
{
    public static async Task InitializeAsync(WebApplication app)
    {
        using var scope = app.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var logger = sp.GetRequiredService<ILoggerFactory>().CreateLogger("SeedData");

        var persisted = sp.GetRequiredService<PersistedGrantDbContext>();
        var configuration = sp.GetRequiredService<ConfigurationDbContext>();
        var identity = sp.GetRequiredService<ApplicationDbContext>();
        foreach (DbContext db in new DbContext[] { persisted, configuration, identity })
            if (db.Database.IsRelational()) await db.Database.MigrateAsync();
            else await db.Database.EnsureCreatedAsync();

        await SyncConfigurationAsync(configuration, app.Configuration, logger);
        await SeedUsersAsync(sp, app.Configuration, logger);

        // Ключ підпису створюється одразу під час старту, а не ліниво на першому запиті:
        // інакше сервіс, що звернувся до /jwks раніше, ніж з'явився ключ, кешує порожній набір ключів.
        var keys = await sp.GetRequiredService<Duende.IdentityServer.Services.KeyManagement.IKeyManager>().GetCurrentKeysAsync();
        logger.LogInformation("Signing keys ready: {Kids}", string.Join(", ", keys.Select(k => k.Id)));
    }

    /// <summary>Config — джерело істини: записи з тим самим ключем перезаписуються (оновлені секрети, redirect URIs).</summary>
    private static async Task SyncConfigurationAsync(ConfigurationDbContext db, IConfiguration config, ILogger logger)
    {
        foreach (var client in Config.Clients(config))
        {
            var existing = await db.Clients.Where(c => c.ClientId == client.ClientId).ToListAsync();
            db.Clients.RemoveRange(existing);
            db.Clients.Add(client.ToEntity());
        }
        foreach (var resource in Config.IdentityResources)
        {
            db.IdentityResources.RemoveRange(await db.IdentityResources.Where(r => r.Name == resource.Name).ToListAsync());
            db.IdentityResources.Add(resource.ToEntity());
        }
        foreach (var scope in Config.ApiScopes)
        {
            db.ApiScopes.RemoveRange(await db.ApiScopes.Where(s => s.Name == scope.Name).ToListAsync());
            db.ApiScopes.Add(scope.ToEntity());
        }
        foreach (var resource in Config.ApiResources)
        {
            db.ApiResources.RemoveRange(await db.ApiResources.Where(r => r.Name == resource.Name).ToListAsync());
            db.ApiResources.Add(resource.ToEntity());
        }
        await db.SaveChangesAsync();
        logger.LogInformation("IdentityServer configuration synced: {Clients} clients, {Apis} API resources, {Scopes} scopes",
            await db.Clients.CountAsync(), await db.ApiResources.CountAsync(), await db.ApiScopes.CountAsync());
    }

    private static async Task SeedUsersAsync(IServiceProvider sp, IConfiguration config, ILogger logger)
    {
        var roles = sp.GetRequiredService<RoleManager<IdentityRole>>();
        foreach (var role in new[] { "User", "Admin" })
            if (!await roles.RoleExistsAsync(role)) await roles.CreateAsync(new IdentityRole(role));

        var password = config["Seed:DemoPassword"];
        if (string.IsNullOrEmpty(password)) return;

        var users = sp.GetRequiredService<UserManager<ApplicationUser>>();
        await EnsureUserAsync(users, "alice", "alice@stayhub.local", "Alice Smith", password, ["Admin", "User"], logger);
        await EnsureUserAsync(users, "bob", "bob@stayhub.local", "Bob Smith", password, ["User"], logger);
    }

    private static async Task EnsureUserAsync(UserManager<ApplicationUser> users, string userName, string email, string name,
        string password, string[] roles, ILogger logger)
    {
        var user = await users.FindByNameAsync(userName);
        if (user is null)
        {
            user = new ApplicationUser { UserName = userName, Email = email, EmailConfirmed = true };
            var result = await users.CreateAsync(user, password);
            if (!result.Succeeded)
            {
                logger.LogWarning("Demo user {User} not created: {Errors}", userName, string.Join("; ", result.Errors.Select(e => e.Description)));
                return;
            }
            await users.AddClaimsAsync(user, [new Claim(JwtClaimTypes.Name, name), new Claim(JwtClaimTypes.Email, email)]);
            logger.LogInformation("Demo user {User} created", userName);
        }
        foreach (var role in roles)
            if (!await users.IsInRoleAsync(user, role)) await users.AddToRoleAsync(user, role);
    }
}
