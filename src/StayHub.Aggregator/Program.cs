using StayHub.Aggregator.Security;
using StayHub.Security;
using System.Reflection;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.OpenApi.Models;
using StayHub.Aggregator.Clients;
using StayHub.Aggregator.Health;
using StayHub.Aggregator.Resilience;
using StayHub.Aggregator.Services;
using StayHub.Bookings.Grpc;
using StayHub.Catalog.Grpc;
using StayHub.Reviews.Grpc;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();                       // Serilog, OpenTelemetry, health, service discovery, CorrelationIdHandler

// ---------- Лаб. 09: автентифікація клієнтів Aggregator (JWT) і сервісний токен Client Credentials для gRPC-викликів
builder.AddPlatformAuthentication(ResourceServer.Aggregator);
builder.Services.AddHttpContextAccessor();
builder.Services.Configure<ServiceClientOptions>(builder.Configuration.GetSection(ServiceClientOptions.Section));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddHttpClient(nameof(ClientCredentialsTokenProvider));
builder.Services.AddSingleton(sp => ActivatorUtilities.CreateInstance<ClientCredentialsTokenProvider>(sp,
    sp.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(ClientCredentialsTokenProvider))));   // singleton — кеш токена
builder.Services.AddTransient<ServiceAuthorizationHandler>();

// ---------- Лаб. 06–07: типізовані gRPC-клієнти з адресою за логічним ім'ям (http://_grpc.catalog-api → service discovery)
// і власною resilience-політикою кожного сервісу: gRPC retry за статусами + HTTP-таймаути й circuit breaker
// (стандартний обробник зі ServiceDefaults спершу прибирається — без нашарування). Обґрунтування — README.
builder.Services.AddResilientGrpcClient<BookingsService.BookingsServiceClient>(ServicePolicies.Bookings);
builder.Services.AddResilientGrpcClient<CatalogService.CatalogServiceClient>(ServicePolicies.Catalog);
builder.Services.AddResilientGrpcClient<ReviewsService.ReviewsServiceClient>(ServicePolicies.Reviews);
builder.Services.AddScoped<BookingsClient>();
builder.Services.AddScoped<CatalogClient>();
builder.Services.AddScoped<ReviewsClient>();

// ---------- Лаб. 06: кеш агрегованих відповідей у Redis (ConnectionStrings:redis від AppHost)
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
    builder.Services.AddDistributedMemoryCache();                     // запуск без Aspire / тести
builder.Services.AddSingleton<AggregateCache>();

builder.Services.AddScoped<AggregationService>();
builder.Services.AddSingleton<AggregatorMetrics>();                   // Лаб. 07: бізнес-метрики

// ---------- Лаб. 07: health checks залежностей (readiness): gRPC Health Checking Protocol кожного сервісу
// (критичні → Unhealthy, reviews-api → Degraded) і Redis (Degraded: кеш необов'язковий)
var health = builder.Services.AddHealthChecks()
    .AddGrpcServiceCheck(builder.Services, ServicePolicies.Bookings)
    .AddGrpcServiceCheck(builder.Services, ServicePolicies.Catalog)
    .AddGrpcServiceCheck(builder.Services, ServicePolicies.Reviews);
if (builder.Configuration.GetConnectionString("redis") is { } redisConnection)
    health.AddRedis(redisConnection, name: "redis-cache", failureStatus: HealthStatus.Degraded,
        tags: ["cache", "redis", "ready"], timeout: TimeSpan.FromSeconds(3));

builder.Services.AddControllers()
    .AddJsonOptions(o => o.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull);
builder.Services.AddProblemDetails(o => o.CustomizeProblemDetails = ctx =>
{
    ctx.ProblemDetails.Instance ??= $"{ctx.HttpContext.Request.Method} {ctx.HttpContext.Request.Path}";
    ctx.ProblemDetails.Extensions["traceId"] = ctx.HttpContext.TraceIdentifier;
});

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(o =>
{
    o.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "StayHub Aggregator",
        Version = "v1",
        Description = "Aggregator Pattern: паралельні gRPC-виклики bookings-api, catalog-api, reviews-api (Лаб. 06), кеш у Redis"
    });
    var xml = Path.Combine(AppContext.BaseDirectory, $"{Assembly.GetExecutingAssembly().GetName().Name}.xml");
    if (File.Exists(xml)) o.IncludeXmlComments(xml);
    o.AddPlatformSecurity(builder.Configuration);
});

var app = builder.Build();
app.MapDefaultEndpoints();                          // CorrelationId middleware, /health, /alive

// Обов'язковий сервіс недоступний → 503 ProblemDetails (а не 500)
app.UseExceptionHandler(errorApp => errorApp.Run(async context =>
{
    var error = context.Features.Get<IExceptionHandlerFeature>()?.Error;
    var (status, title) = error is UpstreamUnavailableException
        ? (StatusCodes.Status503ServiceUnavailable, "Upstream service unavailable")
        : (StatusCodes.Status500InternalServerError, "Unexpected error");
    context.Response.StatusCode = status;
    await Results.Problem(statusCode: status, title: title, detail: error?.Message,
        extensions: new Dictionary<string, object?> { ["traceId"] = context.TraceIdentifier }).ExecuteAsync(context);
}));
app.UseStatusCodePages();

app.UseSwagger();
app.UseSwaggerUI(o => o.UsePlatformOAuth(builder.Configuration, "StayHub Aggregator"));
app.UseAuthentication();                                          // Лаб. 09
app.UseAuthorization();
app.MapGet("/", () => Results.Redirect("/swagger")).ExcludeFromDescription();
app.MapControllers();

app.Run();

/// <summary>Точка входу для WebApplicationFactory у тестах.</summary>
public partial class Program { }
