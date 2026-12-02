using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.Caching.Memory;

namespace StayHub.Catalog.Bll.Caching;

/// <summary>
/// Метрики кешу (Meter "StayHub.Catalog.Cache"; ServiceDefaults підписується на "StayHub.*"):
/// cache.hits / cache.misses з тегом cache.level (L1 | L2) → hit ratio окремо для пам'яті й Redis;
/// cache.invalidations (тег reason), cache.operation.duration, розмір L1 (gauge).
/// </summary>
public sealed class CacheMetrics
{
    public const string MeterName = "StayHub.Catalog.Cache";

    private readonly Counter<long> _hits;
    private readonly Counter<long> _misses;
    private readonly Counter<long> _invalidations;
    private readonly Counter<long> _errors;
    private readonly Histogram<double> _duration;

    public CacheMetrics(IMeterFactory meterFactory, IMemoryCache memory)
    {
        var meter = meterFactory.Create(MeterName);
        _hits = meter.CreateCounter<long>("cache.hits", "{hit}", "Cache hits by level");
        _misses = meter.CreateCounter<long>("cache.misses", "{miss}", "Cache misses by level");
        _invalidations = meter.CreateCounter<long>("cache.invalidations", "{key}", "Invalidated cache keys");
        _errors = meter.CreateCounter<long>("cache.errors", "{error}", "L2 (Redis) failures");
        _duration = meter.CreateHistogram<double>("cache.operation.duration", "ms", "Cache operation duration");

        // поточний стан L1: кількість записів і зайнятий «розмір» (у одиницях Size, ліміт — SizeLimit)
        meter.CreateObservableGauge("cache.l1.entries", () => (memory as MemoryCache)?.GetCurrentStatistics()?.CurrentEntryCount ?? 0,
            "{entry}", "Entries in the in-memory cache");
        meter.CreateObservableGauge("cache.l1.size", () => (memory as MemoryCache)?.GetCurrentStatistics()?.CurrentEstimatedSize ?? 0,
            "{unit}", "Estimated size of the in-memory cache");
    }

    public void Hit(string level, string profile) => _hits.Add(1, Tags(level, profile));
    public void Miss(string level, string profile) => _misses.Add(1, Tags(level, profile));
    public void Invalidated(string reason, int keys) => _invalidations.Add(keys, new TagList { { "reason", reason } });
    public void Error(string operation) => _errors.Add(1, new TagList { { "cache.level", "L2" }, { "operation", operation } });
    public void Duration(string operation, string level, double ms) => _duration.Record(ms, new TagList { { "operation", operation }, { "cache.level", level } });

    private static TagList Tags(string level, string profile) => new() { { "cache.level", level }, { "cache.profile", profile } };
}
