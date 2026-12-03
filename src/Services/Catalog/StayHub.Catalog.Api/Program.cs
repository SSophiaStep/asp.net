using StayHub.Security;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using System.Reflection;
using Microsoft.OpenApi.Models;
using Serilog;
using StayHub.Catalog.Api.Infrastructure;
using StayHub.Catalog.Api.Grpc;
using StayHub.Catalog.Bll;
using StayHub.Catalog.Bll.Caching;
using StayHub.Messaging;
using StayHub.ServiceDefaults;

var builder = WebApplication.CreateBuilder(args);

// ---------- Лаб. 05: спільні налаштування платформи (Serilog, OpenTelemetry, health checks, service discovery)
builder.AddServiceDefaults();

// ---------- Рядок підключення: appsettings.json → ConnectionStrings:CatalogDb,
// перевизначається змінною ConnectionStrings__CatalogDb (так його передає Aspire)
var connectionString = builder.Configuration.GetConnectionString("CatalogDb")
    ?? throw new InvalidOperationException("Connection string 'CatalogDb' is missing");

// ---------- Лаб. 06: кешування. L1 — пам'ять процесу з обмеженням розміру (кожен запис має Size),
// L2 — Redis через Aspire-інтеграцію (рядок підключення ConnectionStrings:redis передає AppHost).
builder.Services.AddMemoryCache(o =>
{
    o.SizeLimit = 10_000;                       // сума Size усіх записів
    o.CompactionPercentage = 0.25;              // при переповненні витіснити 25 % (спершу Low-пріоритет і найстаріші)
    o.ExpirationScanFrequency = TimeSpan.FromMinutes(1);
    o.TrackStatistics = true;                   // hits / misses / розмір — для метрик і health check
});
if (builder.Configuration.GetConnectionString("redis") is not null)
    builder.AddRedisDistributedCache("redis",
        settings => settings.DisableHealthChecks = true,   // власна перевірка нижче: Degraded замість Unhealthy
        configureOptions: o =>
    {
        // кеш — не критична залежність: коротші таймаути, щоб недоступний Redis не гальмував запити
        o.ConnectTimeout = 2000;
        o.SyncTimeout = 1000;
        o.AsyncTimeout = 1000;
        o.AbortOnConnectFail = false;
    });
else
    builder.Services.AddDistributedMemoryCache();   // запуск без Aspire / тести: L2 у пам'яті

// ---------- Лаб. 06: gRPC (окремий HTTP/2-endpoint) з interceptor логування
builder.AddGrpcEndpoint();
builder.Services.AddGrpc(o => o.Interceptors.Add<GrpcLoggingInterceptor>());

// ---------- Лаб. 09: JWT (Auth Service / IdentityServer audience products_api / Keycloak client products-api) + [RequirePermission]
builder.AddPlatformAuthentication(ResourceServer.Products);

// ---------- DI: DbContext + Unit of Work + сервіси (Scoped), AutoMapper, FluentValidation
builder.Services.AddCatalogServices(connectionString, builder.Configuration["AutoMapper:LicenseKey"]);

// ---------- Лаб. 08: RabbitMQ (Aspire.RabbitMQ.Client, IConnection + health check) і публікатор подій
builder.AddEventBus();
builder.Services.AddHostedService<CacheWarmupService>();                   // прогрівання кешу (Лаб. 06)
// ---------- Лаб. 07: health checks. БД — Unhealthy (без неї сервіс не працює); Redis — Degraded:
// кеш необов'язковий, без нього сервіс читає з БД (graceful degradation), тож не має ставати Unhealthy.
var health = builder.Services.AddHealthChecks()
    .AddSqlServer(new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(connectionString) { ConnectTimeout = 3 }.ConnectionString,
        healthQuery: "SELECT 1;", name: "catalog-db",
        failureStatus: HealthStatus.Unhealthy, tags: ["database", "sql", Extensions.ReadyTag], timeout: TimeSpan.FromSeconds(5))
    .AddCheck<CacheHealthCheck>("catalog-cache", tags: ["cache"]);
if (builder.Configuration.GetConnectionString("redis") is { } redisConnection)
    health.AddRedis(redisConnection, name: "redis-cache", failureStatus: HealthStatus.Degraded,
        tags: ["cache", "redis", Extensions.ReadyTag], timeout: TimeSpan.FromSeconds(3));
builder.Services.AddGrpcHealthChecks(o => o.Services.Map("", r => r.Tags.Contains(Extensions.ReadyTag)));   // grpc.health.v1: SERVING ⇔ залежності "ready" здорові


builder.Services.AddControllers();
builder.Services.AddProblemDetails(o => o.CustomizeProblemDetails = ctx =>
{
    ctx.ProblemDetails.Instance ??= $"{ctx.HttpContext.Request.Method} {ctx.HttpContext.Request.Path}";
    ctx.ProblemDetails.Extensions["traceId"] = ctx.HttpContext.TraceIdentifier;
});
builder.Services.AddExceptionHandler<CatalogExceptionHandler>();

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(o =>
{
    o.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "StayHub Catalog API",
        Version = "v1",
        Description = "Мікросервіс «Каталог готелів» (Лаб. 03): EF Core Code-First, Repository/Unit of Work, " +
                      "Specification, пагінація/фільтрація/сортування, FluentValidation, ProblemDetails"
    });
    var xml = Path.Combine(AppContext.BaseDirectory, $"{Assembly.GetExecutingAssembly().GetName().Name}.xml");
    if (File.Exists(xml)) o.IncludeXmlComments(xml);
    o.AddPlatformSecurity(builder.Configuration);                // Лаб. 09: Authorize — Bearer / OAuth2 PKCE
});

var app = builder.Build();
app.MapDefaultEndpoints();                          // CorrelationId middleware, /health, /alive

// ---------- Лаб. 10: режим --migrate-only — Kubernetes Job застосовує міграції один раз і завершується,
// а репліки Deployment стартують з Database__MigrateOnStartup=false (без гонки міграцій між подами).
if (args.Contains("--migrate-only"))
{
    var seedOnly = app.Configuration.GetValue("Database:Seed", true) && !app.Environment.IsProduction();
    await app.Services.MigrateAndSeedCatalogAsync(seedOnly, app.Logger);
    app.Logger.LogInformation("Catalog database migrated (seed: {Seed}); exiting (--migrate-only)", seedOnly);
    return;
}

// ---------- Міграції + програмний сідінг (ідемпотентні). Сідінг вимикається в production.
if (app.Configuration.GetValue("Database:MigrateOnStartup", true))
{
    var seed = app.Configuration.GetValue("Database:Seed", true) && !app.Environment.IsProduction();
    await app.Services.MigrateAndSeedCatalogAsync(seed, app.Logger);
}

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseSerilogRequestLogging();

app.UseSwagger();
app.UseSwaggerUI(o => o.UsePlatformOAuth(builder.Configuration, "StayHub Catalog API"));

app.UseAuthentication();                                          // Лаб. 09
app.UseAuthorization();

app.MapGet("/", () => Results.Redirect("/swagger")).ExcludeFromDescription();
app.MapControllers();
app.MapGrpcService<CatalogGrpcService>();
app.MapGrpcHealthChecksService();                                          // Лаб. 07                                  // Лаб. 06

app.Run();

/// <summary>Потрібно для WebApplicationFactory у тестах.</summary>
public partial class Program { }
