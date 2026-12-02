using Microsoft.Extensions.Diagnostics.HealthChecks;
using MongoDB.Bson;
using StayHub.Reviews.Infrastructure.Persistence;

namespace StayHub.Reviews.Infrastructure.HealthChecks;

/// <summary>Перевірка підключення до MongoDB командою ping (детально — Лаб. 07).</summary>
public sealed class MongoHealthCheck(MongoDbContext context) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext healthContext, CancellationToken ct = default)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(3));
            await context.Database.RunCommandAsync<BsonDocument>(new BsonDocument("ping", 1), cancellationToken: cts.Token);
            return HealthCheckResult.Healthy("MongoDB is reachable");
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy("MongoDB is not reachable", ex);
        }
    }
}
