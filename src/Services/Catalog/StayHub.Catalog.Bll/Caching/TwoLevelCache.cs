using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace StayHub.Catalog.Bll.Caching;

/// <summary>Дворівневий кеш: L1 — IMemoryCache (процес), L2 — IDistributedCache (Redis, спільний для реплік).</summary>
public interface ITwoLevelCache
{
    /// <summary>Cache-aside: L1 → L2 → factory (БД); проміжні рівні заповнюються на зворотному шляху.</summary>
    Task<T?> GetOrCreateAsync<T>(string key, CacheProfile profile, Func<CancellationToken, Task<T?>> factory, CancellationToken ct)
        where T : class;

    /// <summary>Видалити ключі з обох рівнів (синхронно з операцією запису).</summary>
    Task InvalidateAsync(string reason, CancellationToken ct, params string[] keys);

    /// <summary>Поточна версія групи ключів (для масової інвалідації списків).</summary>
    Task<long> GetVersionAsync(string versionKey, CancellationToken ct);

    /// <summary>Нова версія групи → усі старі ключі групи більше не читаються (і доживають TTL).</summary>
    Task BumpVersionAsync(string versionKey, string reason, CancellationToken ct);

    /// <summary>Стан для health check: чи доступний L2, коли він знову буде використаний.</summary>
    CacheStatus GetStatus();
}

public sealed record CacheStatus(bool L2Available, DateTimeOffset? L2RetryAt, long L1Entries, long L1Size, long? L1SizeLimit,
    long L1TotalHits, long L1TotalMisses);

/// <summary>
/// Ручна реалізація дворівневого кешу (аналог HybridCache), щоб було видно механізм:
/// <list type="bullet">
/// <item>L1 має коротший TTL, ніж L2; кожен запис L1 має Size (SizeLimit задано в AddMemoryCache).</item>
/// <item>DTO в Redis серіалізуються System.Text.Json; ключі з префіксом "catalog:".</item>
/// <item>Збій Redis не ламає запит: помилка логується, L2 вимикається на 30 с, читання йде з БД (graceful degradation).</item>
/// </list>
/// </summary>
public sealed class TwoLevelCache(
    IMemoryCache memory, IDistributedCache distributed, CacheMetrics metrics, ILogger<TwoLevelCache> logger) : ITwoLevelCache
{
    private static readonly TimeSpan L2Backoff = TimeSpan.FromSeconds(30);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // спільний для всіх екземплярів (TwoLevelCache — Singleton), тому static не потрібен
    private long _l2DisabledUntilTicks;

    private bool L2Enabled => DateTimeOffset.UtcNow.UtcTicks >= Interlocked.Read(ref _l2DisabledUntilTicks);

    public async Task<T?> GetOrCreateAsync<T>(string key, CacheProfile profile, Func<CancellationToken, Task<T?>> factory,
        CancellationToken ct) where T : class
    {
        // ---------- L1: пам'ять процесу
        var started = Stopwatch.GetTimestamp();
        if (memory.TryGetValue(key, out T? value) && value is not null)
        {
            metrics.Hit("L1", profile.Name);
            metrics.Duration("get", "L1", Elapsed(started));
            logger.LogDebug("Cache hit {CacheKey} at {CacheLevel} ({CacheProfile})", key, "L1", profile.Name);
            return value;
        }
        metrics.Miss("L1", profile.Name);
        logger.LogDebug("Cache miss {CacheKey} at {CacheLevel}", key, "L1");

        // ---------- L2: Redis
        var bytes = await TryL2Async(() => distributed.GetAsync(key, ct), "get");
        if (bytes is not null)
        {
            value = JsonSerializer.Deserialize<T>(bytes, Json);
            if (value is not null)
            {
                metrics.Hit("L2", profile.Name);
                metrics.Duration("get", "L2", Elapsed(started));
                SetL1(key, value, profile);                                          // заповнюємо L1 на зворотному шляху
                logger.LogDebug("Cache hit {CacheKey} at {CacheLevel}: {Bytes} bytes, L1 refilled for {L1Ttl}",
                    key, "L2", bytes.Length, profile.L1Absolute);
                return value;
            }
        }
        metrics.Miss("L2", profile.Name);
        logger.LogInformation("Cache miss {CacheKey} at L1 and L2 ({CacheProfile}) — loading from database", key, profile.Name);

        // ---------- БД
        value = await factory(ct);
        if (value is null) return null;                                              // «немає даних» не кешуємо

        var payload = JsonSerializer.SerializeToUtf8Bytes(value, Json);
        await TryL2Async(async () =>
        {
            await distributed.SetAsync(key, payload,
                new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = profile.L2Absolute }, ct);
            return Array.Empty<byte>();
        }, "set");
        SetL1(key, value, profile);
        logger.LogDebug("Cache filled {CacheKey}: {Bytes} bytes, L1 {L1Ttl}, L2 {L2Ttl}", key, payload.Length,
            profile.L1Absolute, profile.L2Absolute);
        return value;
    }

    public async Task InvalidateAsync(string reason, CancellationToken ct, params string[] keys)
    {
        foreach (var key in keys)
        {
            memory.Remove(key);
            await TryL2Async(async () => { await distributed.RemoveAsync(key, ct); return Array.Empty<byte>(); }, "remove");
        }
        metrics.Invalidated(reason, keys.Length);
        logger.LogInformation("Cache invalidated {CacheKeys}, reason {Reason}", keys, reason);
    }

    public async Task<long> GetVersionAsync(string versionKey, CancellationToken ct)
    {
        if (memory.TryGetValue(versionKey, out long cached)) return cached;
        var bytes = await TryL2Async(() => distributed.GetAsync(versionKey, ct), "get");
        var version = bytes is { Length: 8 } ? BitConverter.ToInt64(bytes) : 0;
        // версія в L1 живе дуже коротко: інші репліки побачать BumpVersion через Redis за ≤ 5 с
        memory.Set(versionKey, version, new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(5) });
        return version;
    }

    public async Task BumpVersionAsync(string versionKey, string reason, CancellationToken ct)
    {
        var next = DateTimeOffset.UtcNow.UtcTicks;                                    // монотонно зростає, без read-modify-write
        memory.Set(versionKey, next, new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(5) });
        await TryL2Async(async () =>
        {
            await distributed.SetAsync(versionKey, BitConverter.GetBytes(next), new DistributedCacheEntryOptions(), ct);
            return Array.Empty<byte>();
        }, "set");
        metrics.Invalidated(reason, 1);
        logger.LogInformation("Cache group {CacheKey} invalidated (new version {Version}), reason {Reason}", versionKey, next, reason);
    }

    public CacheStatus GetStatus()
    {
        var stats = (memory as MemoryCache)?.GetCurrentStatistics();
        var until = Interlocked.Read(ref _l2DisabledUntilTicks);
        return new CacheStatus(L2Enabled, L2Enabled ? null : new DateTimeOffset(until, TimeSpan.Zero),
            stats?.CurrentEntryCount ?? 0, stats?.CurrentEstimatedSize ?? 0, null, stats?.TotalHits ?? 0, stats?.TotalMisses ?? 0);
    }

    private void SetL1<T>(string key, T value, CacheProfile profile) => memory.Set(key, value, new MemoryCacheEntryOptions
    {
        Size = profile.Size,                                        // обов'язково, коли задано SizeLimit
        AbsoluteExpirationRelativeToNow = profile.L1Absolute,
        SlidingExpiration = profile.L1Sliding,
        Priority = profile.L1Sliding is null ? CacheItemPriority.Normal : CacheItemPriority.High
    });

    /// <summary>Будь-яка помилка Redis → лог + L2 вимикається на 30 с; запит продовжується без кешу.</summary>
    private async Task<byte[]?> TryL2Async(Func<Task<byte[]?>> operation, string name)
    {
        if (!L2Enabled) return null;
        var started = Stopwatch.GetTimestamp();
        try
        {
            var result = await operation();
            metrics.Duration(name, "L2", Elapsed(started));
            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Interlocked.Exchange(ref _l2DisabledUntilTicks, DateTimeOffset.UtcNow.Add(L2Backoff).UtcTicks);
            metrics.Error(name);
            logger.LogWarning(ex, "Distributed cache (L2) {Operation} failed — Redis skipped for {Backoff}, reading from database",
                name, L2Backoff);
            return null;
        }
    }

    private static double Elapsed(long started) => Stopwatch.GetElapsedTime(started).TotalMilliseconds;
}
