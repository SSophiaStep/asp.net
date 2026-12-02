using System.Reflection;
using Microsoft.OpenApi.Models;
using Serilog;
using StayHub.Catalog.Api.Infrastructure;
using StayHub.Catalog.Api.Grpc;
using StayHub.Catalog.Bll;
using StayHub.Catalog.Bll.Caching;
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
    builder.AddRedisDistributedCache("redis", configureOptions: o =>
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

// ---------- DI: DbContext + Unit of Work + сервіси (Scoped), AutoMapper, FluentValidation
builder.Services.AddCatalogServices(connectionString, builder.Configuration["AutoMapper:LicenseKey"]);
builder.Services.AddHostedService<CacheWarmupService>();                   // прогрівання кешу (Лаб. 06)
builder.Services.AddHealthChecks().AddCheck<CacheHealthCheck>("catalog-cache");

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
});

var app = builder.Build();
app.MapDefaultEndpoints();                          // CorrelationId middleware, /health, /alive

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
app.UseSwaggerUI(o => o.DocumentTitle = "StayHub Catalog API");

app.MapGet("/", () => Results.Redirect("/swagger")).ExcludeFromDescription();
app.MapControllers();
app.MapGrpcService<CatalogGrpcService>();                                  // Лаб. 06

app.Run();

/// <summary>Потрібно для WebApplicationFactory у тестах.</summary>
public partial class Program { }
