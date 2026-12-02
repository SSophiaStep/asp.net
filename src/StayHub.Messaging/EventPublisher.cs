using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;

namespace StayHub.Messaging;

/// <summary>Публікація інтеграційних подій. Викликається ЛИШЕ після успішного збереження змін у БД.</summary>
public interface IEventPublisher
{
    Task PublishAsync(IntegrationEvent @event, string routingKey, CancellationToken ct = default);
}

/// <summary>
/// RabbitMQ-публікатор: JSON (camelCase), persistent-доставка, MessageId = EventId, Type = тип події,
/// заголовки x-correlation-id / x-schema-version / traceparent. Канал з publisher confirms —
/// BasicPublishAsync завершується, коли брокер підтвердив прийом повідомлення.
/// </summary>
public sealed class RabbitMqEventPublisher(IConnection connection, IHttpContextAccessor http, ILogger<RabbitMqEventPublisher> logger)
    : IEventPublisher
{
    public const string CorrelationHeader = "x-correlation-id";
    public const string SchemaVersionHeader = "x-schema-version";

    private readonly SemaphoreSlim _topologyLock = new(1, 1);
    private bool _topologyDeclared;

    public async Task PublishAsync(IntegrationEvent @event, string routingKey, CancellationToken ct = default)
    {
        // CorrelationId поточного HTTP-запиту (CorrelationIdMiddleware кладе його в заголовки запиту)
        if (@event.CorrelationId is null && http.HttpContext?.Request.Headers["X-Correlation-Id"].ToString() is { Length: > 0 } cid)
            @event = @event.WithCorrelationId(cid);

        var eventType = @event.GetType().Name;
        using var activity = TracePropagation.StartPublishActivity(CatalogTopology.Exchange, routingKey, @event);

        await using var channel = await connection.CreateChannelAsync(
            new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true), ct);
        await EnsureTopologyAsync(channel, ct);

        var props = new BasicProperties
        {
            Persistent = true,                                              // повідомлення переживе перезапуск брокера
            ContentType = "application/json",
            MessageId = @event.EventId.ToString(),
            Type = eventType,
            Timestamp = new AmqpTimestamp(new DateTimeOffset(@event.OccurredAt).ToUnixTimeSeconds()),
            CorrelationId = @event.CorrelationId,
            Headers = new Dictionary<string, object?>
            {
                [CorrelationHeader] = @event.CorrelationId,
                [SchemaVersionHeader] = @event.SchemaVersion
            }
        };
        TracePropagation.Inject(props.Headers);

        var body = JsonSerializer.SerializeToUtf8Bytes(@event, @event.GetType(), MessagingJson.Options);
        await channel.BasicPublishAsync(CatalogTopology.Exchange, routingKey, mandatory: false, props, body, ct);

        logger.LogInformation("Published {EventType} {EventId} to {Exchange}/{RoutingKey} (CorrelationId {CorrelationId})",
            eventType, @event.EventId, CatalogTopology.Exchange, routingKey, @event.CorrelationId);
    }

    private async Task EnsureTopologyAsync(IChannel channel, CancellationToken ct)
    {
        if (_topologyDeclared) return;
        await _topologyLock.WaitAsync(ct);
        try
        {
            if (_topologyDeclared) return;
            await CatalogTopology.DeclareExchangesAsync(channel, ct);
            _topologyDeclared = true;
        }
        finally
        {
            _topologyLock.Release();
        }
    }
}

/// <summary>Запуск без брокера (тести, сервіс без Aspire): подія лише логується.</summary>
public sealed class LoggingOnlyEventPublisher(ILogger<LoggingOnlyEventPublisher> logger) : IEventPublisher
{
    public Task PublishAsync(IntegrationEvent @event, string routingKey, CancellationToken ct = default)
    {
        logger.LogWarning("Message broker is not configured — {EventType} {EventId} ({RoutingKey}) was not published",
            @event.GetType().Name, @event.EventId, routingKey);
        return Task.CompletedTask;
    }
}
