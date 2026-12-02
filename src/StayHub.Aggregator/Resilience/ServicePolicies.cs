using Grpc.Core;
using Grpc.Net.Client.Configuration;
using Grpc.Net.ClientFactory;
using Microsoft.Extensions.Http.Resilience;
using Polly;
using StayHub.Aggregator.Clients;

namespace StayHub.Aggregator.Resilience;

/// <summary>
/// Параметри resilience для одного сервісу. Обґрунтування значень — README (Лаб. 07, таблиця політик).
/// </summary>
public sealed record ServicePolicy(
    string Service,
    bool Critical,
    int GrpcMaxAttempts,              // gRPC retry: 1 перша спроба + повтори за статусами Unavailable / ResourceExhausted
    TimeSpan GrpcInitialBackoff,
    TimeSpan GrpcMaxBackoff,
    TimeSpan AttemptTimeout,          // HTTP: таймаут однієї спроби
    TimeSpan TotalTimeout,            // HTTP: загальний таймаут (= gRPC-дедлайн виклику)
    double FailureRatio,              // circuit breaker
    int MinimumThroughput,
    TimeSpan SamplingDuration,
    TimeSpan BreakDuration)
{
    /// <summary>Дедлайн gRPC-виклику узгоджено із загальним таймаутом HTTP-обробника.</summary>
    public TimeSpan Deadline => TotalTimeout;
}

public static class ServicePolicies
{
    /// <summary>
    /// Критичний: без бронювання картки немає (503). Більше повторів, чутливіший breaker (30 %),
    /// довший загальний час — краще трохи почекати, ніж віддати помилку.
    /// </summary>
    public static readonly ServicePolicy Bookings = new(ServiceNames.Bookings, Critical: true,
        GrpcMaxAttempts: 4, GrpcInitialBackoff: TimeSpan.FromMilliseconds(200), GrpcMaxBackoff: TimeSpan.FromSeconds(2),
        AttemptTimeout: TimeSpan.FromSeconds(2), TotalTimeout: TimeSpan.FromSeconds(8),
        FailureRatio: 0.3, MinimumThroughput: 5, SamplingDuration: TimeSpan.FromSeconds(20), BreakDuration: TimeSpan.FromSeconds(15));

    /// <summary>Критичний: опис готелю й типи номерів — суть картки. Політика як у bookings-api.</summary>
    public static readonly ServicePolicy Catalog = Bookings with { Service = ServiceNames.Catalog };

    /// <summary>
    /// Некритичний: без відгуків Aggregator поверне часткову відповідь. Один повтор, короткі таймаути,
    /// breaker терпиміший до поодиноких збоїв (50 %), але довше розімкнений — не «добиваємо» сервіс, що відновлюється.
    /// </summary>
    public static readonly ServicePolicy Reviews = new(ServiceNames.Reviews, Critical: false,
        GrpcMaxAttempts: 2, GrpcInitialBackoff: TimeSpan.FromMilliseconds(100), GrpcMaxBackoff: TimeSpan.FromMilliseconds(500),
        AttemptTimeout: TimeSpan.FromSeconds(1), TotalTimeout: TimeSpan.FromSeconds(3),
        FailureRatio: 0.5, MinimumThroughput: 4, SamplingDuration: TimeSpan.FromSeconds(10), BreakDuration: TimeSpan.FromSeconds(30));

    public static ServicePolicy For(string service) => service switch
    {
        ServiceNames.Bookings => Bookings,
        ServiceNames.Catalog => Catalog,
        ServiceNames.Reviews => Reviews,
        _ => throw new ArgumentOutOfRangeException(nameof(service))
    };

    /// <summary>
    /// gRPC-клієнт сервісу з власною політикою:
    /// <list type="number">
    /// <item>retry за gRPC-статусами (ServiceConfig/RetryPolicy): gRPC повертає Unavailable у трейлерах з HTTP 200,
    /// тож HTTP-обробник такі збої не бачить;</item>
    /// <item>HTTP Standard Resilience Handler зі ServiceDefaults спершу прибирається (RemoveAllResilienceHandlers),
    /// а потім додається власний — без нашарування. HTTP-повтори для gRPC вимкнені (усі gRPC-виклики — POST,
    /// DisableForUnsafeHttpMethods), щоб повтори не множилися з gRPC retry; обробник дає таймаути й circuit breaker.</item>
    /// </list>
    /// </summary>
    public static IServiceCollection AddResilientGrpcClient<TClient>(this IServiceCollection services, ServicePolicy policy)
        where TClient : class
    {
        var client = services
            .AddGrpcClient<TClient>(o => o.Address = ServiceNames.Grpc(policy.Service))
            .ConfigureChannel(channel => channel.ServiceConfig = new ServiceConfig
            {
                MethodConfigs =
                {
                    new MethodConfig
                    {
                        Names = { MethodName.Default },
                        RetryPolicy = new RetryPolicy
                        {
                            MaxAttempts = policy.GrpcMaxAttempts,
                            InitialBackoff = policy.GrpcInitialBackoff,
                            MaxBackoff = policy.GrpcMaxBackoff,
                            BackoffMultiplier = 2,                                   // експоненційно; gRPC додає jitter сам
                            RetryableStatusCodes = { StatusCode.Unavailable, StatusCode.ResourceExhausted }
                        }
                    }
                }
            })
            .RemoveAllResilienceHandlers();
        client.AddStandardResilienceHandler()
            .Configure((o, sp) => Apply(o, policy, sp.GetRequiredService<ILoggerFactory>().CreateLogger("StayHub.Aggregator.Resilience")));
        // Лаб. 09: Bearer-токен (Client Credentials / токен користувача) — після resilience-обробника, тобто на кожну спробу
        client.AddHttpMessageHandler<StayHub.Aggregator.Security.ServiceAuthorizationHandler>();
        return services;
    }

    public static void Apply(HttpStandardResilienceOptions o, ServicePolicy policy, ILogger logger)
    {
        o.Retry.MaxRetryAttempts = policy.Critical ? 3 : 1;
        o.Retry.Delay = TimeSpan.FromMilliseconds(policy.Critical ? 200 : 100);
        o.Retry.BackoffType = DelayBackoffType.Exponential;
        o.Retry.UseJitter = true;                                                    // без thundering herd
        o.Retry.DisableForUnsafeHttpMethods();                                       // gRPC = POST → повторює gRPC retry

        o.AttemptTimeout.Timeout = policy.AttemptTimeout;
        o.TotalRequestTimeout.Timeout = policy.TotalTimeout;

        o.CircuitBreaker.FailureRatio = policy.FailureRatio;
        o.CircuitBreaker.MinimumThroughput = policy.MinimumThroughput;
        o.CircuitBreaker.SamplingDuration = policy.SamplingDuration;                // ≥ 2 × AttemptTimeout (валідація Polly)
        o.CircuitBreaker.BreakDuration = policy.BreakDuration;
        o.CircuitBreaker.OnOpened = args =>
        {
            logger.LogError("Circuit for {Service} OPENED for {BreakDuration}: calls are rejected immediately ({Reason})",
                policy.Service, args.BreakDuration, args.Outcome.Exception?.Message ?? args.Outcome.Result?.StatusCode.ToString());
            return ValueTask.CompletedTask;
        };
        o.CircuitBreaker.OnHalfOpened = _ =>
        {
            logger.LogWarning("Circuit for {Service} HALF-OPEN: probing with a trial request", policy.Service);
            return ValueTask.CompletedTask;
        };
        o.CircuitBreaker.OnClosed = _ =>
        {
            logger.LogInformation("Circuit for {Service} CLOSED: {Service} is healthy again", policy.Service, policy.Service);
            return ValueTask.CompletedTask;
        };
    }
}
