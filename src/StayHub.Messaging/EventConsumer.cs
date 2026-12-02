using System.Diagnostics.Metrics;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace StayHub.Messaging;

/// <summary>Обробник одного типу події. Має бути ідемпотентним (EventId) — RabbitMQ гарантує at-least-once.</summary>
public interface IIntegrationEventHandler<in TEvent> where TEvent : IntegrationEvent
{
    Task HandleAsync(TEvent @event, CancellationToken ct);
}

/// <summary>Постійний збій (дані не можна обробити повтором): повідомлення одразу йде в DLQ.</summary>
public sealed class PermanentMessageException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Рішення щодо повідомлення після обробки.</summary>
public enum DeliveryDecision { Ack, Retry, DeadLetter }

/// <summary>Чиста логіка вибору рішення — окремо, щоб її було легко тестувати.</summary>
public static class DeliveryPolicy
{
    public const int MaxRetries = 3;
    public const string RetryCountHeader = "x-retry-count";

    public static DeliveryDecision Decide(Exception? error, int attempt) => error switch
    {
        null => DeliveryDecision.Ack,
        JsonException or PermanentMessageException or NotSupportedException => DeliveryDecision.DeadLetter,   // від повтору не зникне
        _ when attempt >= MaxRetries => DeliveryDecision.DeadLetter,
        _ => DeliveryDecision.Retry
    };

    public static int ReadAttempt(IDictionary<string, object?>? headers)
        => headers is not null && headers.TryGetValue(RetryCountHeader, out var v) && v is not null ? Convert.ToInt32(v) : 0;
}

/// <summary>Маршрут: тип події (BasicProperties.Type) → десеріалізація → обробник у scope повідомлення.</summary>
public sealed class EventConsumerOptions
{
    internal Dictionary<string, (Type EventType, Func<IServiceProvider, IntegrationEvent, CancellationToken, Task> Handle)> Routes { get; } = new();

    public required QueueDefinition Queue { get; init; }
    public ushort PrefetchCount { get; init; } = 10;
    public int MaxSupportedSchemaVersion { get; init; } = 1;

    public EventConsumerOptions On<TEvent, THandler>()
        where TEvent : IntegrationEvent where THandler : IIntegrationEventHandler<TEvent>
    {
        Routes[typeof(TEvent).Name] = (typeof(TEvent),
            (sp, e, ct) => sp.GetRequiredService<THandler>().HandleAsync((TEvent)e, ct));
        return this;
    }
}

/// <summary>
/// Споживач черги як BackgroundService: канал, топологія, BasicQos, AsyncEventingBasicConsumer,
/// BasicConsumeAsync(autoAck: false). Рішення: успіх → Ack; тимчасовий збій → повторна публікація з
/// x-retry-count + 1 і Ack оригіналу; постійний збій або вичерпані спроби → Nack(requeue: false) → DLX → DLQ.
/// </summary>
public sealed class EventConsumer : BackgroundService
{
    private readonly IConnection _connection;
    private readonly IServiceScopeFactory _scopes;
    private readonly EventConsumerOptions _options;
    private readonly ILogger<EventConsumer> _logger;
    private readonly Counter<long> _processed;
    private long _dlqDepth;
    private IChannel? _channel;

    public EventConsumer(IConnection connection, IServiceScopeFactory scopes, EventConsumerOptions options,
        ILogger<EventConsumer> logger, IMeterFactory meterFactory)
    {
        _connection = connection;
        _scopes = scopes;
        _options = options;
        _logger = logger;
        var meter = meterFactory.Create("StayHub.Messaging");
        _processed = meter.CreateCounter<long>("messaging.messages.processed", "{message}", "Consumed messages by outcome");
        meter.CreateObservableGauge("messaging.dlq.depth", () => new Measurement<long>(Interlocked.Read(ref _dlqDepth),
            new KeyValuePair<string, object?>("queue", options.Queue.DeadLetterQueue)), "{message}", "Messages waiting in DLQ");
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var queue = _options.Queue;
        _channel = await _connection.CreateChannelAsync(cancellationToken: stoppingToken);
        await CatalogTopology.DeclareQueueAsync(_channel, queue, stoppingToken);
        await _channel.BasicQosAsync(prefetchSize: 0, prefetchCount: _options.PrefetchCount, global: false, stoppingToken);

        var consumer = new AsyncEventingBasicConsumer(_channel);
        consumer.ReceivedAsync += (_, ea) => OnMessageAsync(ea, stoppingToken);
        await _channel.BasicConsumeAsync(queue.Name, autoAck: false, consumer, stoppingToken);
        _logger.LogInformation("Consuming {Queue} (bindings {Bindings}, prefetch {Prefetch}, DLQ {DeadLetterQueue})",
            queue.Name, queue.Bindings, _options.PrefetchCount, queue.DeadLetterQueue);

        // глибина DLQ для метрики (моніторинг «тихих» збоїв)
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                Interlocked.Exchange(ref _dlqDepth, await _channel.MessageCountAsync(queue.DeadLetterQueue, stoppingToken));
                await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to read depth of {DeadLetterQueue}", queue.DeadLetterQueue);
                await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken).ContinueWith(_ => { });
            }
        }
    }

    private async Task OnMessageAsync(BasicDeliverEventArgs ea, CancellationToken stoppingToken)
    {
        var props = ea.BasicProperties;
        var headers = props.Headers;
        var queue = _options.Queue.Name;
        var eventType = props.Type ?? "(unknown)";
        var attempt = DeliveryPolicy.ReadAttempt(headers);
        var correlationId = ReadHeader(headers, RabbitMqEventPublisher.CorrelationHeader) ?? props.CorrelationId;

        using var activity = TracePropagation.StartConsumerActivity(headers, queue, props.MessageId, eventType);
        using var scope = _logger.BeginScope(new Dictionary<string, object?>
        {
            ["CorrelationId"] = correlationId, ["EventId"] = props.MessageId, ["EventType"] = eventType, ["Queue"] = queue
        });

        Exception? error = null;
        IntegrationEvent? @event = null;
        try
        {
            @event = Deserialize(props, ea.Body);
            _logger.LogInformation("Received {EventType} {EventId} from {Queue} (attempt {Attempt})", eventType, props.MessageId, queue, attempt + 1);

            await using var serviceScope = _scopes.CreateAsyncScope();
            await _options.Routes[eventType].Handle(serviceScope.ServiceProvider, @event, stoppingToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
        {
            error = ex;
        }

        var decision = DeliveryPolicy.Decide(error, attempt);
        activity?.SetTag("messaging.outcome", decision.ToString());
        _processed.Add(1, new KeyValuePair<string, object?>("queue", queue),
            new KeyValuePair<string, object?>("event.type", eventType), new KeyValuePair<string, object?>("outcome", decision.ToString()));

        switch (decision)
        {
            case DeliveryDecision.Ack:
                await _channel!.BasicAckAsync(ea.DeliveryTag, multiple: false, stoppingToken);
                _logger.LogInformation("Processed {EventType} {EventId}: ack", eventType, props.MessageId);
                break;

            case DeliveryDecision.Retry:
                // requeue не дає змінити заголовок → публікуємо копію з x-retry-count + 1, оригінал підтверджуємо
                var retryProps = new BasicProperties(props)
                {
                    Headers = new Dictionary<string, object?>(headers ?? new Dictionary<string, object?>())
                    {
                        [DeliveryPolicy.RetryCountHeader] = attempt + 1
                    }
                };
                await Task.Delay(TimeSpan.FromMilliseconds(500 * (attempt + 1)), stoppingToken);   // проста затримка перед повтором
                await _channel!.BasicPublishAsync(ea.Exchange, ea.RoutingKey, mandatory: false, retryProps, ea.Body, stoppingToken);
                await _channel.BasicAckAsync(ea.DeliveryTag, multiple: false, stoppingToken);
                _logger.LogWarning(error, "Processing {EventType} {EventId} failed (business context: {Event}) — retry {Attempt}/{MaxRetries}",
                    eventType, props.MessageId, @event, attempt + 1, DeliveryPolicy.MaxRetries);
                break;

            case DeliveryDecision.DeadLetter:
                await _channel!.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false, stoppingToken);   // → DLX → DLQ
                _logger.LogError(error, "{EventType} {EventId} sent to {DeadLetterQueue} after {Attempts} attempt(s): {Reason} (business context: {Event})",
                    eventType, props.MessageId, _options.Queue.DeadLetterQueue, attempt + 1, error?.Message, @event);
                break;
        }
    }

    private IntegrationEvent Deserialize(IReadOnlyBasicProperties props, ReadOnlyMemory<byte> body)
    {
        if (props.Type is null || !_options.Routes.TryGetValue(props.Type, out var route))
            throw new PermanentMessageException($"Unsupported event type '{props.Type}'");

        if (props.Headers is { } h && h.TryGetValue(RabbitMqEventPublisher.SchemaVersionHeader, out var v) && v is not null
            && Convert.ToInt32(v) > _options.MaxSupportedSchemaVersion)
            throw new PermanentMessageException($"Schema version {v} of {props.Type} is not supported");

        return (IntegrationEvent?)JsonSerializer.Deserialize(body.Span, route.EventType, MessagingJson.Options)
               ?? throw new JsonException("Empty message body");
    }

    private static string? ReadHeader(IDictionary<string, object?>? headers, string key)
        => headers is not null && headers.TryGetValue(key, out var v)
            ? v switch { byte[] b => System.Text.Encoding.UTF8.GetString(b), string s => s, _ => null }
            : null;

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        if (_channel is not null) await _channel.CloseAsync(cancellationToken);   // коректне завершення: незавершені повідомлення повернуться в чергу
    }
}
