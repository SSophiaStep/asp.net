using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace StayHub.Aggregator.Services;

/// <summary>
/// Бізнес-метрики Aggregator (Meter "StayHub.Aggregator", Singleton через IMeterFactory).
/// Теги з низькою кардинальністю: endpoint (booking_card | hotel_overview), result
/// (complete | partial | not_found | unavailable), service — жодних id бронювань чи користувачів.
/// </summary>
public sealed class AggregatorMetrics
{
    public const string MeterName = "StayHub.Aggregator";

    private readonly Counter<long> _requests;
    private readonly Counter<long> _partial;
    private readonly Histogram<double> _duration;
    private long _inFlight;

    public AggregatorMetrics(IMeterFactory meterFactory)
    {
        var meter = meterFactory.Create(MeterName);
        _requests = meter.CreateCounter<long>("aggregator.requests", "{request}", "Aggregated requests by endpoint and result");
        _partial = meter.CreateCounter<long>("aggregator.partial_responses", "{response}", "Partial responses by unavailable service");
        _duration = meter.CreateHistogram<double>("aggregator.request.duration", "ms", "Aggregation duration (success and failure)");
        meter.CreateObservableGauge("aggregator.requests.in_flight", () => Interlocked.Read(ref _inFlight),
            "{request}", "Aggregations currently in progress");
    }

    /// <summary>Вимірює операцію: тривалість пишеться і для успішних, і для невдалих виконань.</summary>
    public async Task<T?> MeasureAsync<T>(string endpoint, Func<Task<T?>> operation, Func<T, (string Result, IEnumerable<string> Unavailable)> classify)
        where T : class
    {
        Interlocked.Increment(ref _inFlight);
        var started = Stopwatch.GetTimestamp();
        var result = "unavailable";
        try
        {
            var value = await operation();
            if (value is null) { result = "not_found"; return null; }

            var (r, unavailable) = classify(value);
            result = r;
            foreach (var service in unavailable)
                _partial.Add(1, new TagList { { "endpoint", endpoint }, { "service", service } });
            return value;
        }
        finally
        {
            var tags = new TagList { { "endpoint", endpoint }, { "result", result } };
            _requests.Add(1, tags);
            _duration.Record(Stopwatch.GetElapsedTime(started).TotalMilliseconds, tags);
            Interlocked.Decrement(ref _inFlight);
        }
    }
}
