using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text.Json;
using Microsoft.Extensions.Caching.Distributed;

namespace StayHub.Aggregator.Services;

/// <summary>
/// Кеш агрегованих відповідей у Redis (IDistributedCache).
/// <list type="bullet">
/// <item>Ключ — з параметрів запиту: aggregator:booking:{id}:full, aggregator:hotel:{id}:overview.</item>
/// <item>Перевіряється ДО паралельних gRPC-викликів; при попаданні сервіси взагалі не викликаються.</item>
/// <item>TTL 30 с — коротший за кеші окремих сервісів (Каталог: 2–10 хв), інакше склеєна відповідь
/// виглядала б «свіжішою», ніж дані, з яких її зібрано.</item>
/// <item>Часткові відповіді (є warnings) не кешуються — інакше 30 с усі бачили б «дірку» навіть після відновлення сервісу.</item>
/// <item>Збій Redis не ламає запит: агрегуємо без кешу.</item>
/// </list>
/// </summary>
public sealed class AggregateCache
{
    public const string MeterName = "StayHub.Aggregator.Cache";
    public static readonly TimeSpan Ttl = TimeSpan.FromSeconds(30);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly IDistributedCache _cache;
    private readonly ILogger<AggregateCache> _logger;
    private readonly Counter<long> _hits;
    private readonly Counter<long> _misses;
    private static readonly TimeSpan Backoff = TimeSpan.FromSeconds(30);
    private long _disabledUntilTicks;                                  // після збою Redis не чіпаємо 30 с

    private bool Enabled => DateTimeOffset.UtcNow.UtcTicks >= Interlocked.Read(ref _disabledUntilTicks);

    private void Disable(Exception ex, string operation, string key)
    {
        Interlocked.Exchange(ref _disabledUntilTicks, DateTimeOffset.UtcNow.Add(Backoff).UtcTicks);
        _logger.LogWarning(ex, "Aggregate cache {Operation} failed for {CacheKey} — Redis skipped for {Backoff}", operation, key, Backoff);
    }

    public AggregateCache(IDistributedCache cache, ILogger<AggregateCache> logger, IMeterFactory meterFactory)
    {
        _cache = cache;
        _logger = logger;
        var meter = meterFactory.Create(MeterName);
        _hits = meter.CreateCounter<long>("cache.hits", "{hit}", "Aggregated response cache hits");
        _misses = meter.CreateCounter<long>("cache.misses", "{miss}", "Aggregated response cache misses");
    }

    public static string BookingCardKey(long id) => $"aggregator:booking:{id}:full";
    public static string HotelOverviewKey(long id) => $"aggregator:hotel:{id}:overview";

    public async Task<T?> GetOrAggregateAsync<T>(string key, Func<Task<T?>> aggregate, Func<T, bool> isComplete, CancellationToken ct)
        where T : class
    {
        var tags = new TagList { { "cache.level", "L2" }, { "cache.profile", key.Split(':')[1] } };
        try
        {
            if (Enabled && await _cache.GetAsync(key, ct) is { } bytes)
            {
                _hits.Add(1, tags);
                _logger.LogInformation("Aggregate cache hit {CacheKey} ({Bytes} bytes) — no gRPC calls", key, bytes.Length);
                Activity.Current?.SetTag("aggregator.cache", "hit");
                return JsonSerializer.Deserialize<T>(bytes, Json);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Disable(ex, "read", key);
        }

        _misses.Add(1, tags);
        _logger.LogInformation("Aggregate cache miss {CacheKey}", key);
        Activity.Current?.SetTag("aggregator.cache", "miss");

        var result = await aggregate();
        if (result is null) return null;
        if (!isComplete(result))
        {
            _logger.LogInformation("Partial response for {CacheKey} is not cached", key);
            return result;
        }

        if (!Enabled) return result;
        try
        {
            await _cache.SetAsync(key, JsonSerializer.SerializeToUtf8Bytes(result, Json),
                new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = Ttl }, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Disable(ex, "write", key);
        }
        return result;
    }
}
