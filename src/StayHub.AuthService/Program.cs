using System.Reflection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.OpenApi.Models;
using Serilog;
using StayHub.AuthService.Data;
using StayHub.AuthService.Services;
using StayHub.Security;
using StayHub.ServiceDefaults;

// =====================================================================
// Лаб. 09, Ч. 1 — Auth Service: ASP.NET Core Identity (окрема база IdentityDb через Aspire) + JWT.
// Access token 15 хв (у тілі відповіді), refresh token 7 днів (HttpOnly cookie, у БД — хеш, ротація).
// Доступ через Gateway: /auth/** і /users/**.
// =====================================================================
var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();

var jwt = builder.Configuration.GetSection(JwtSettings.Section).Get<JwtSettings>() ?? new JwtSettings();
if (jwt.SecretKey.Length < 32)
    throw new InvalidOperationException("Jwt:SecretKey is missing or shorter than 32 chars (AppHost parameter jwt-secret / user secrets).");

// ---------- IdentityDb: рядок підключення ConnectionStrings:IdentityDb передає AppHost
var connectionString = builder.Configuration.GetConnectionString("IdentityDb");
builder.Services.AddDbContext<ApplicationDbContext>(o =>
{
    if (connectionString is null) o.UseInMemoryDatabase(builder.Configuration["InMemoryDbName"] ?? "IdentityDb");   // тести / запуск без бази
    else o.UseSqlServer(connectionString, sql => sql.EnableRetryOnFailure(3));
});

// ---------- ASP.NET Core Identity: політика паролів, lockout, обов'язкове підтвердження email.
// AddIdentityCore (а не AddIdentity): без cookie-схем Identity — API працює лише з JWT.
builder.Services.AddIdentityCore<ApplicationUser>(o =>
    {
        o.Password.RequiredLength = 8;
        o.Password.RequireDigit = true;
        o.Password.RequireLowercase = true;
        o.Password.RequireUppercase = true;
        o.Password.RequireNonAlphanumeric = true;
        o.Password.RequiredUniqueChars = 4;

        o.Lockout.AllowedForNewUsers = true;
        o.Lockout.MaxFailedAccessAttempts = 5;
        o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);

        o.User.RequireUniqueEmail = true;
        o.SignIn.RequireConfirmedEmail = true;                          // login заблоковано до підтвердження email
    })
    .AddRoles<IdentityRole>()
    .AddEntityFrameworkStores<ApplicationDbContext>()
    .AddSignInManager()
    .AddDefaultTokenProviders();
// токени підтвердження email / скидання пароля — з обмеженим терміном дії (одноразовість: security stamp)
builder.Services.Configure<DataProtectionTokenProviderOptions>(o => o.TokenLifespan = TimeSpan.FromHours(3));

// Сервіс працює за Gateway: X-Forwarded-Host / Proto / For від YARP — посилання в листах ведуть на Gateway, IP у refresh tokens — клієнта.
// Доступ до сервісу лише через Gateway (у Kubernetes / Aspire він не публікується назовні), тому довіряємо проксі.
builder.Services.Configure<Microsoft.AspNetCore.Builder.ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.All;
    o.KnownNetworks.Clear();
    o.KnownProxies.Clear();
});

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<TokenService>();
builder.Services.AddSingleton<MockEmailSender>();
builder.Services.AddSingleton<IEmailSender>(sp => sp.GetRequiredService<MockEmailSender>());

// ---------- Валідація JWT (той самий issuer / secret, що й у Gateway та мікросервісах)
builder.AddPlatformAuthentication(ResourceServer.Auth);

var health = builder.Services.AddHealthChecks();
if (connectionString is not null)
    health.AddSqlServer(new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(connectionString) { ConnectTimeout = 3 }.ConnectionString,
        name: "identity-db", failureStatus: HealthStatus.Unhealthy, tags: ["database", Extensions.ReadyTag], timeout: TimeSpan.FromSeconds(5));

builder.Services.AddControllers();
builder.Services.AddProblemDetails(o => o.CustomizeProblemDetails = ctx =>
    ctx.ProblemDetails.Extensions["traceId"] = ctx.HttpContext.TraceIdentifier);
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(o =>
{
    o.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "StayHub Auth Service",
        Version = "v1",
        Description = "Лаб. 09: ASP.NET Core Identity + JWT (access 15 хв, refresh 7 днів з ротацією в HttpOnly cookie), " +
                      "email verification, password reset, ролі User / Admin"
    });
    o.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.Http, Scheme = "bearer", BearerFormat = "JWT",
        Description = "Access token з POST /auth/login"
    });
    o.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        [new OpenApiSecurityScheme { Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" } }] = []
    });
    var xml = Path.Combine(AppContext.BaseDirectory, $"{Assembly.GetExecutingAssembly().GetName().Name}.xml");
    if (File.Exists(xml)) o.IncludeXmlComments(xml);
});

var app = builder.Build();
app.MapDefaultEndpoints();

await IdentitySeeder.InitializeAsync(app.Services, app.Configuration, app.Logger);   // міграції + ролі User/Admin + admin

app.UseForwardedHeaders();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseSerilogRequestLogging();
app.UseSwagger();
app.UseSwaggerUI(o => o.DocumentTitle = "StayHub Auth Service");

app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/", () => Results.Redirect("/swagger")).ExcludeFromDescription();
app.MapControllers();

// Mock email: «поштова скринька» — лише в Development (посилання підтвердження / скидання пароля)
if (app.Environment.IsDevelopment())
    app.MapGet("/dev/emails", (MockEmailSender sender, string? to) =>
            sender.Outbox.Where(m => to is null || m.To.Equals(to, StringComparison.OrdinalIgnoreCase)).Reverse())
        .WithTags("Dev");

app.Run();

/// <summary>Точка входу для WebApplicationFactory у тестах.</summary>
public partial class Program { }
