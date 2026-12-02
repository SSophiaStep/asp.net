using System.Diagnostics;
using System.Text;
using OpenTelemetry;
using OpenTelemetry.Context.Propagation;

namespace StayHub.Messaging;

/// <summary>
/// Передача контексту трасування через брокер (W3C traceparent / tracestate у заголовках повідомлення).
/// Publisher: span типу Producer + Inject; consumer: Extract + span типу Consumer як нащадок →
/// один trace: HTTP-запит → публікація → обробка в іншому сервісі → запити до БД.
/// ActivitySource "StayHub.Messaging" підключено в ServiceDefaults.
/// </summary>
public static class TracePropagation
{
    public const string SourceName = "StayHub.Messaging";
    public static readonly ActivitySource Source = new(SourceName);

    // W3C TraceContext + Baggage (Propagators.DefaultTextMapPropagator налаштовує OpenTelemetry SDK)
    private static readonly TextMapPropagator Propagator = new CompositeTextMapPropagator(
        [new TraceContextPropagator(), new BaggagePropagator()]);

    public static Activity? StartPublishActivity(string exchange, string routingKey, IntegrationEvent @event)
    {
        var activity = Source.StartActivity($"{exchange} publish", ActivityKind.Producer);
        activity?.SetTag("messaging.system", "rabbitmq");
        activity?.SetTag("messaging.operation.type", "publish");
        activity?.SetTag("messaging.destination.name", exchange);
        activity?.SetTag("messaging.rabbitmq.destination.routing_key", routingKey);
        activity?.SetTag("messaging.message.id", @event.EventId.ToString());
        activity?.SetTag("stayhub.event.type", @event.GetType().Name);
        return activity;
    }

    public static void Inject(IDictionary<string, object?> headers)
    {
        if (Activity.Current is not { } activity) return;
        Propagator.Inject(new PropagationContext(activity.Context, Baggage.Current), headers,
            static (h, key, value) => h[key] = value);
    }

    public static PropagationContext Extract(IDictionary<string, object?>? headers)
        => Propagator.Extract(default, headers, static (h, key) =>
            h is not null && h.TryGetValue(key, out var value)
                ? value switch
                {
                    byte[] bytes => [Encoding.UTF8.GetString(bytes)],              // так приходять з брокера
                    string s => [s],
                    _ => []
                }
                : []);

    public static Activity? StartConsumerActivity(IDictionary<string, object?>? headers, string queue, string? messageId, string? eventType)
    {
        var parent = Extract(headers);
        Baggage.Current = parent.Baggage;
        var activity = Source.StartActivity($"{queue} process", ActivityKind.Consumer, parent.ActivityContext);
        activity?.SetTag("messaging.system", "rabbitmq");
        activity?.SetTag("messaging.operation.type", "process");
        activity?.SetTag("messaging.destination.name", queue);
        activity?.SetTag("messaging.message.id", messageId);
        activity?.SetTag("stayhub.event.type", eventType);
        return activity;
    }
}
