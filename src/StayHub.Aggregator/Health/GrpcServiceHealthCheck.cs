using Grpc.Core;
using Grpc.Health.V1;
using Grpc.Net.ClientFactory;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using StayHub.Aggregator.Clients;
using StayHub.Aggregator.Resilience;

namespace StayHub.Aggregator.Health;

/// <summary>
/// Перевірка gRPC-залежності за стандартним протоколом grpc.health.v1 (сервіси: AddGrpcHealthChecks +
/// MapGrpcHealthChecksService). Короткий дедлайн 2 с; RpcException → статус збою реєстрації
/// (Unhealthy для критичних сервісів, Degraded для некритичного reviews-api). Перевірка ідемпотентна.
/// </summary>
public sealed class GrpcServiceHealthCheck(GrpcClientFactory clients, string service, ILogger<GrpcServiceHealthCheck> logger)
    : IHealthCheck
{
    public static readonly TimeSpan Deadline = TimeSpan.FromSeconds(2);

    public static string ClientName(string service) => $"health-{service}";

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
    {
        try
        {
            var client = clients.CreateClient<Grpc.Health.V1.Health.HealthClient>(ClientName(service));
            var reply = await client.CheckAsync(new HealthCheckRequest(), deadline: DateTime.UtcNow.Add(Deadline), cancellationToken: ct);
            return reply.Status == HealthCheckResponse.Types.ServingStatus.Serving
                ? HealthCheckResult.Healthy($"{service} is serving")
                : new HealthCheckResult(context.Registration.FailureStatus, $"{service} status: {reply.Status}");
        }
        catch (RpcException ex)
        {
            logger.LogWarning("Health check of {Service} failed: gRPC {GrpcStatus} {Detail}", service, ex.StatusCode, ex.Status.Detail);
            return new HealthCheckResult(context.Registration.FailureStatus, $"{service} is unavailable ({ex.StatusCode})", ex);
        }
    }
}

public static class GrpcHealthRegistration
{
    /// <summary>Health-клієнт без resilience (перевірка має бути швидкою) + перевірка з тегами grpc/downstream/ready.</summary>
    public static IHealthChecksBuilder AddGrpcServiceCheck(this IHealthChecksBuilder health, IServiceCollection services, ServicePolicy policy)
    {
        services.AddGrpcClient<Grpc.Health.V1.Health.HealthClient>(GrpcServiceHealthCheck.ClientName(policy.Service),
                o => o.Address = ServiceNames.Grpc(policy.Service))
            .RemoveAllResilienceHandlers();

        return health.Add(new HealthCheckRegistration(
            policy.Service,
            sp => new GrpcServiceHealthCheck(sp.GetRequiredService<GrpcClientFactory>(), policy.Service,
                sp.GetRequiredService<ILogger<GrpcServiceHealthCheck>>()),
            failureStatus: policy.Critical ? HealthStatus.Unhealthy : HealthStatus.Degraded,
            tags: ["grpc", "downstream", "ready"],
            timeout: TimeSpan.FromSeconds(3)));
    }
}
