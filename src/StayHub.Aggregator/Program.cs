using System.Reflection;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.OpenApi.Models;
using StayHub.Aggregator.Clients;
using StayHub.Aggregator.Services;
using StayHub.Bookings.Grpc;
using StayHub.Catalog.Grpc;
using StayHub.Reviews.Grpc;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();                       // Serilog, OpenTelemetry, health, service discovery, CorrelationIdHandler

// ---------- Лаб. 06: типізовані gRPC-клієнти. Адреса — логічне ім'я ресурсу AppHost і його endpoint "grpc"
// (http://_grpc.catalog-api → service discovery). Клієнти створюються фабрикою HttpClient, тож resilience,
// service discovery і CorrelationIdHandler зі ServiceDefaults діють і для gRPC; HTTP/2-з'єднання перевикористовується.
builder.Services.AddGrpcClient<BookingsService.BookingsServiceClient>(o => o.Address = ServiceNames.Grpc(ServiceNames.Bookings));
builder.Services.AddGrpcClient<CatalogService.CatalogServiceClient>(o => o.Address = ServiceNames.Grpc(ServiceNames.Catalog));
builder.Services.AddGrpcClient<ReviewsService.ReviewsServiceClient>(o => o.Address = ServiceNames.Grpc(ServiceNames.Reviews));
builder.Services.AddScoped<BookingsClient>();
builder.Services.AddScoped<CatalogClient>();
builder.Services.AddScoped<ReviewsClient>();

// ---------- Лаб. 06: кеш агрегованих відповідей у Redis (ConnectionStrings:redis від AppHost)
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
    builder.Services.AddDistributedMemoryCache();                     // запуск без Aspire / тести
builder.Services.AddSingleton<AggregateCache>();

// Resilience зі ServiceDefaults, але з короткими таймаутами: недоступний сервіс має швидко
// дати часткову відповідь, а не тримати клієнта 30 с (детально про resilience — Лаб. 07)
builder.Services.ConfigureAll<HttpStandardResilienceOptions>(o =>
{
    o.Retry.MaxRetryAttempts = 1;
    o.Retry.Delay = TimeSpan.FromMilliseconds(200);
    o.AttemptTimeout.Timeout = TimeSpan.FromSeconds(2);
    o.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(5);
    // після кількох збоїв поспіль circuit breaker відкривається — наступні запити отримують
    // часткову відповідь миттєво, без очікування таймауту недоступного сервісу
    o.CircuitBreaker.MinimumThroughput = 2;
    o.CircuitBreaker.FailureRatio = 0.5;
    o.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(10);
    o.CircuitBreaker.BreakDuration = TimeSpan.FromSeconds(15);
});

builder.Services.AddScoped<AggregationService>();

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
app.UseSwaggerUI(o => o.DocumentTitle = "StayHub Aggregator");
app.MapGet("/", () => Results.Redirect("/swagger")).ExcludeFromDescription();
app.MapControllers();

app.Run();

/// <summary>Точка входу для WebApplicationFactory у тестах.</summary>
public partial class Program { }
