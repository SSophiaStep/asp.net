using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Mappers;
using Duende.IdentityServer.EntityFramework.Options;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Serilog;
using StayHub.IdentityServer.Data;
using StayHub.IdentityServer.Models;
using StayHub.ServiceDefaults;

namespace StayHub.IdentityServer;

internal static class HostingExtensions
{
    public static WebApplication ConfigureServices(this WebApplicationBuilder builder)
    {
        builder.AddServiceDefaults();                       // Serilog, OpenTelemetry, health, CorrelationId
        builder.Services.AddRazorPages();                   // Quickstart UI: Account/Login, Consent, Logout, Grants ...

        // ---------- ОКРЕМА база IdentityServerDb (ізоляція від бізнес-мікросервісів).
        // Три контексти в одній базі: ApplicationDbContext (Identity), ConfigurationDbContext, PersistedGrantDbContext.
        var connectionString = builder.Configuration.GetConnectionString("IdentityServerDb");
        var migrationsAssembly = typeof(HostingExtensions).Assembly.GetName().Name;
        void UseDatabase(DbContextOptionsBuilder b, string inMemoryName)
        {
            if (connectionString is null) b.UseInMemoryDatabase(inMemoryName);                       // тести
            else b.UseSqlServer(connectionString, sql => sql.MigrationsAssembly(migrationsAssembly).EnableRetryOnFailure(3));
        }

        builder.Services.AddDbContext<ApplicationDbContext>(o => UseDatabase(o, "is-identity"));
        builder.Services.AddIdentity<ApplicationUser, IdentityRole>(o =>
            {
                o.Password.RequiredLength = 8;
                o.Lockout.MaxFailedAccessAttempts = 5;
                o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
                o.User.RequireUniqueEmail = true;
            })
            .AddEntityFrameworkStores<ApplicationDbContext>()
            .AddDefaultTokenProviders();

        builder.Services
            .AddIdentityServer(o =>
            {
                o.Events.RaiseErrorEvents = true;
                o.Events.RaiseInformationEvents = true;
                o.Events.RaiseFailureEvents = true;
                o.Events.RaiseSuccessEvents = true;
                o.EmitStaticAudienceClaim = false;          // aud = ApiResource (orders_api ...), а не "<issuer>/resources"
                o.LicenseKey = builder.Configuration["IdentityServer:LicenseKey"];   // Community Edition key (необов'язково в розробці)
            })
            .AddAspNetIdentity<ApplicationUser>()            // користувачі та ролі з ASP.NET Identity
            .AddConfigurationStore(o => o.ConfigureDbContext = b => UseDatabase(b, "is-configuration"))
            .AddOperationalStore(o =>
            {
                o.ConfigureDbContext = b => UseDatabase(b, "is-operational");
                o.EnableTokenCleanup = true;                // прибирання прострочених grants
                o.TokenCleanupInterval = 3600;
            });

        var health = builder.Services.AddHealthChecks();
        if (connectionString is not null)
            health.AddSqlServer(new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(connectionString) { ConnectTimeout = 3 }.ConnectionString,
                name: "identityserver-db", failureStatus: HealthStatus.Unhealthy, tags: ["database", Extensions.ReadyTag],
                timeout: TimeSpan.FromSeconds(5));

        return builder.Build();
    }

    public static WebApplication ConfigurePipeline(this WebApplication app)
    {
        app.MapDefaultEndpoints();
        app.UseSerilogRequestLogging();
        if (app.Environment.IsDevelopment()) app.UseDeveloperExceptionPage();

        app.UseStaticFiles();
        app.UseRouting();
        app.UseIdentityServer();                            // /.well-known/openid-configuration, /connect/authorize, /connect/token ...
        app.UseAuthorization();
        app.MapRazorPages().RequireAuthorization();
        return app;
    }
}
