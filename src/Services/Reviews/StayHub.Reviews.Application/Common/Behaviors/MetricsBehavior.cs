using System.Diagnostics;
using System.Diagnostics.Metrics;
using MediatR;
using StayHub.Reviews.Application.Reviews.Commands;
using StayHub.Reviews.Application.Discussions.Commands;

namespace StayHub.Reviews.Application.Common.Behaviors;

/// <summary>
/// Лаб. 07: бізнес-метрики сервісу відгуків (Meter "StayHub.Reviews.Api", Singleton через IMeterFactory).
/// Теги з низькою кардинальністю: request (назва команди/запиту), kind, status, rating 1..5, action — без id.
/// </summary>
public sealed class ReviewMetrics
{
    public const string MeterName = "StayHub.Reviews.Api";

    private readonly Counter<long> _reviewsCreated;
    private readonly Counter<long> _reviewsModerated;
    private readonly Counter<long> _messagesPosted;
    private readonly Histogram<double> _duration;
    private long _inFlight;

    public ReviewMetrics(IMeterFactory meterFactory)
    {
        var meter = meterFactory.Create(MeterName);
        _reviewsCreated = meter.CreateCounter<long>("reviews.created", "{review}", "Created reviews by rating");
        _reviewsModerated = meter.CreateCounter<long>("reviews.moderated", "{review}", "Moderation actions");
        _messagesPosted = meter.CreateCounter<long>("discussions.messages.posted", "{message}", "Messages posted to discussions");
        _duration = meter.CreateHistogram<double>("reviews.request.duration", "ms", "Duration of commands and queries");
        meter.CreateObservableGauge("reviews.requests.in_flight", () => Interlocked.Read(ref _inFlight),
            "{request}", "Commands and queries in progress");
    }

    public void ReviewCreated(int rating, bool verified)
        => _reviewsCreated.Add(1, new TagList { { "review.rating", rating }, { "review.verified", verified } });

    public void ReviewModerated(string action) => _reviewsModerated.Add(1, new TagList { { "action", action } });

    public void MessagePosted() => _messagesPosted.Add(1);

    internal void Started() => Interlocked.Increment(ref _inFlight);

    internal void Finished(string request, string kind, bool success, double ms)
    {
        Interlocked.Decrement(ref _inFlight);
        _duration.Record(ms, new TagList { { "request", request }, { "kind", kind }, { "status", success ? "success" : "failure" } });
    }
}

/// <summary>
/// Pipeline behavior: тривалість кожної команди/запиту (успішних і невдалих) і бізнес-лічильники після успіху.
/// Обробники Лаб. 04 не змінюються.
/// </summary>
public sealed class MetricsBehavior<TRequest, TResponse>(ReviewMetrics metrics) : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken ct)
    {
        var name = typeof(TRequest).Name;
        var kind = name.EndsWith("Command", StringComparison.Ordinal) ? "command" : "query";
        metrics.Started();
        var started = Stopwatch.GetTimestamp();
        var success = false;
        try
        {
            var response = await next();
            success = true;
            switch (request)
            {
                case CreateReviewCommand c: metrics.ReviewCreated(c.Rating, c.BookingId is not null); break;
                case ModerateReviewCommand m: metrics.ReviewModerated(m.Action.ToLowerInvariant()); break;
                case PostMessageCommand: metrics.MessagePosted(); break;
            }
            return response;
        }
        finally
        {
            metrics.Finished(name, kind, success, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
    }
}
