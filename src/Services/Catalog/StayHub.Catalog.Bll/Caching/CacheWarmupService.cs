using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StayHub.Catalog.Bll.Abstractions;
using StayHub.Catalog.Bll.Dtos;

namespace StayHub.Catalog.Bll.Caching;

/// <summary>
/// Прогрівання кешу: найчастіше запитувані дані (перша сторінка опублікованих готелів, їхні картки,
/// довідник зручностей) завантажуються одразу після старту й далі оновлюються кожні 5 хвилин.
/// </summary>
public sealed class CacheWarmupService(IServiceScopeFactory scopes, ILogger<CacheWarmupService> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);
    private const int HotelsToWarm = 20;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);                     // після міграцій і сідінгу
        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                await WarmAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Cache warm-up failed, next attempt in {Interval}", Interval);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task WarmAsync(CancellationToken ct)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        await using var scope = scopes.CreateAsyncScope();
        var hotels = scope.ServiceProvider.GetRequiredService<IHotelService>();
        var amenities = scope.ServiceProvider.GetRequiredService<IAmenityService>();

        var page = await hotels.GetListAsync(new HotelQuery { Page = 1, PageSize = HotelsToWarm }, ct);
        foreach (var hotel in page.Items)
            await hotels.GetByIdAsync(hotel.Id, ct);                                  // DbContext не потокобезпечний → послідовно
        await amenities.GetAllAsync(ct);

        logger.LogInformation("Cache warm-up completed: {HotelsCount} hotel card(s) and amenities in {ElapsedMs:0} ms",
            page.Items.Count, System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    }
}

/// <summary>Статистика кешу в /health: L1 (записи, розмір, hits/misses) і стан Redis (L2).</summary>
public sealed class CacheHealthCheck(ITwoLevelCache cache) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
    {
        var s = cache.GetStatus();
        var total = s.L1TotalHits + s.L1TotalMisses;
        var data = new Dictionary<string, object>
        {
            ["l1.entries"] = s.L1Entries,
            ["l1.size"] = s.L1Size,
            ["l1.hits"] = s.L1TotalHits,
            ["l1.misses"] = s.L1TotalMisses,
            ["l1.hitRatio"] = total == 0 ? 0 : Math.Round((double)s.L1TotalHits / total, 3),
            ["l2.available"] = s.L2Available
        };
        // недоступний Redis — Degraded, а не Unhealthy: сервіс працює далі, читаючи з БД
        return Task.FromResult(s.L2Available
            ? HealthCheckResult.Healthy("L1 + L2 cache available", data)
            : HealthCheckResult.Degraded($"Redis (L2) unavailable, retry at {s.L2RetryAt:O}; serving from L1 and database", data: data));
    }
}
