using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Hosting;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Serilog;
using Serilog.Events;
using Serilog.Formatting.Compact;

namespace Microsoft.Extensions.Hosting;

/// <summary>
/// Спільні налаштування, які підключає кожен сервіс платформи StayHub:
/// Serilog (структуровані логи) → OpenTelemetry (трасування, метрики, логи по OTLP у Dashboard),
/// health checks, service discovery, resilience і CorrelationId для HttpClient.
/// </summary>
public static class Extensions
{
    /// <summary>ActivitySource / Meter з таким ім'ям автоматично потрапляють у трасування та метрики.</summary>
    public const string MongoDbActivitySource = "MongoDB.Driver.Core.Extensions.DiagnosticSources";

    private const string HealthEndpointPath = "/health";
    private const string AlivenessEndpointPath = "/alive";
    public const string LivenessPath = "/health/live";
    public const string ReadinessPath = "/health/ready";

    /// <summary>Теги health checks: live — лише процес; ready — залежності, без яких сервіс не приймає трафік.</summary>
    public const string LiveTag = "live";
    public const string ReadyTag = "ready";

    public static TBuilder AddServiceDefaults<TBuilder>(this TBuilder builder) where TBuilder : IHostApplicationBuilder
    {
        builder.AddSerilogDefaults();
        builder.ConfigureOpenTelemetry();
        builder.AddDefaultHealthChecks();

        builder.Services.AddServiceDiscovery();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddTransient<StayHub.ServiceDefaults.CorrelationIdHandler>();
        builder.Services.ConfigureHttpClientDefaults(http =>
        {
            // retry, timeout, circuit breaker; окремий pipeline (і circuit breaker) на кожен сервіс —
            // інакше недоступність одного сервісу «розмикала» б виклики до всіх
            // Лаб. 07: повтори лише для ідемпотентних методів — POST/PUT/PATCH/DELETE не повторюються,
            // інакше повторний запит міг би, наприклад, двічі створити бронювання.
            http.AddStandardResilienceHandler(o => o.Retry.DisableForUnsafeHttpMethods()).SelectPipelineByAuthority();
            http.AddServiceDiscovery();                                           // http://catalog-api → реальна адреса
            http.AddHttpMessageHandler<StayHub.ServiceDefaults.CorrelationIdHandler>();
        });

        return builder;
    }

    /// <summary>
    /// Serilog замість стандартного провайдера. writeToProviders: true — записи йдуть далі в інші провайдери,
    /// зокрема OpenTelemetry → вкладка Structured logs у Dashboard (консоль Dashboard читає лише Console logs).
    /// Рівні можна перевизначити в секції "Serilog" appsettings.json сервісу.
    /// </summary>
    public static TBuilder AddSerilogDefaults<TBuilder>(this TBuilder builder) where TBuilder : IHostApplicationBuilder
    {
        var serviceName = builder.Configuration["OTEL_SERVICE_NAME"] ?? builder.Environment.ApplicationName;
        var isDevelopment = builder.Environment.IsDevelopment();
        var environment = builder.Environment.EnvironmentName;

        // Лише Serilog (консоль) + OpenTelemetry (додається в ConfigureOpenTelemetry): без цього стандартний
        // Console-провайдер дублював би кожен запис звичайним текстом поруч із JSON
        builder.Logging.ClearProviders();

        builder.Services.AddSerilog((services, cfg) => cfg
            .MinimumLevel.Is(isDevelopment ? LogEventLevel.Debug : LogEventLevel.Information)
            .MinimumLevel.Override("Microsoft", LogEventLevel.Information)
            .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
            .MinimumLevel.Override("Microsoft.EntityFrameworkCore", LogEventLevel.Warning)
            .MinimumLevel.Override("System.Net.Http.HttpClient", LogEventLevel.Warning)
            .MinimumLevel.Override("Polly", LogEventLevel.Warning)
            .MinimumLevel.Override("Yarp", LogEventLevel.Warning)
            .MinimumLevel.Override("Grpc", LogEventLevel.Warning)                // власний interceptor логує виклики
            .ReadFrom.Configuration(builder.Configuration)                       // перевизначення з appsettings
            .Enrich.FromLogContext()                                              // CorrelationId з middleware
            .Enrich.WithProperty("ServiceName", serviceName)
            .Enrich.WithProperty("Environment", environment)
            .Enrich.WithMachineName()
            .Enrich.WithThreadId()
            .Enrich.With<ActivityEnricher>()                                      // TraceId, SpanId
            .WriteTo.Console(new CompactJsonFormatter()),                         // JSON у Console logs
            writeToProviders: true);                                              // → OpenTelemetry → Structured logs

        return builder;
    }

    public static TBuilder ConfigureOpenTelemetry<TBuilder>(this TBuilder builder) where TBuilder : IHostApplicationBuilder
    {
        builder.Logging.AddOpenTelemetry(o =>
        {
            o.IncludeFormattedMessage = true;
            o.IncludeScopes = true;                                               // CorrelationId зі scope
        });

        builder.Services.AddOpenTelemetry()
            .WithMetrics(m => m
                .AddMeter(builder.Environment.ApplicationName)                    // власні метрики (Gateway)
                .AddMeter("StayHub.Catalog.Cache", "StayHub.Aggregator.Cache")    // Лаб. 06: cache.hits / cache.misses
                .AddMeter("StayHub.Bookings.Api", "StayHub.Catalog.Api",          // Лаб. 07: бізнес-метрики сервісів
                          "StayHub.Reviews.Api", "StayHub.Aggregator")
                .AddMeter("StayHub.Messaging")                                    // Лаб. 08: messaging.messages.processed, messaging.dlq.depth
                .AddMeter("Polly")                                                // Лаб. 07: resilience.polly.* (OnRetry, OnCircuitOpened…)
                .AddMeter("StayHub.*")                                            // інші власні метрики платформи
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddRuntimeInstrumentation())
            .WithTracing(t => t
                .AddSource(builder.Environment.ApplicationName)                   // власні spans (Aggregator)
                .AddSource("StayHub.*")                                           // spans бізнес-операцій сервісів
                .AddSource("StayHub.Messaging")                                   // Лаб. 08: publish / process через RabbitMQ
                .AddSource(MongoDbActivitySource)                                 // MongoDB (Reviews)
                .AddSource("Yarp.ReverseProxy")                                   // проксування в Gateway
                .AddAspNetCoreInstrumentation(o =>
                    o.Filter = ctx => !ctx.Request.Path.StartsWithSegments(HealthEndpointPath)
                                      && !ctx.Request.Path.StartsWithSegments(AlivenessEndpointPath))
                .AddHttpClientInstrumentation()
                .AddSqlClientInstrumentation());                                  // Dapper, ADO.NET, EF Core (SQL-текст у db.query.text)

        // Адресу OTLP-колектора (Dashboard) Aspire передає змінною OTEL_EXPORTER_OTLP_ENDPOINT
        if (!string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
            builder.Services.AddOpenTelemetry().UseOtlpExporter();

        return builder;
    }

    public static TBuilder AddDefaultHealthChecks<TBuilder>(this TBuilder builder) where TBuilder : IHostApplicationBuilder
    {
        builder.Services.AddHealthChecks()
            .AddCheck("self", () => HealthCheckResult.Healthy(), [LiveTag]);
        return builder;
    }

    /// <summary>
    /// Викликати одразу після Build(): CorrelationId middleware стає першим у конвеєрі; health endpoints:
    /// <list type="bullet">
    /// <item>/health/live (і /alive) — liveness: лише сам процес (тег "live"), без зовнішніх залежностей, &lt; 100 мс;</item>
    /// <item>/health/ready — readiness: залежності з тегом "ready" (БД, Redis, gRPC-сервіси) з JSON-деталями;</item>
    /// <item>/health — усі перевірки з JSON-деталями (його використовує AppHost: WithHttpHealthCheck).</item>
    /// </list>
    /// Лаб. 07: endpoints доступні в усіх середовищах (їх потребують проби Kubernetes у Лаб. 10);
    /// відповідь містить лише статуси й тривалості перевірок, без рядків підключення.
    /// </summary>
    public static WebApplication MapDefaultEndpoints(this WebApplication app)
    {
        app.UseMiddleware<StayHub.ServiceDefaults.CorrelationIdMiddleware>();

        var live = new HealthCheckOptions { Predicate = r => r.Tags.Contains(LiveTag) };
        app.MapHealthChecks(LivenessPath, live);
        app.MapHealthChecks(AlivenessEndpointPath, live);
        app.MapHealthChecks(ReadinessPath, new HealthCheckOptions
        {
            Predicate = r => r.Tags.Contains(ReadyTag),
            ResponseWriter = StayHub.ServiceDefaults.HealthResponseWriter.WriteJsonAsync
        });
        app.MapHealthChecks(HealthEndpointPath, new HealthCheckOptions
        {
            ResponseWriter = StayHub.ServiceDefaults.HealthResponseWriter.WriteJsonAsync
        });
        return app;
    }
}
