using RabbitMQ.Client;

namespace StayHub.Messaging;

/// <summary>Routing keys подій Каталогу: "{сутність}.{подія}" — для шаблонів topic exchange (* — одне слово, # — будь-яка кількість).</summary>
public static class RoutingKeys
{
    public const string RoomTypePriceChanged = "room_type.price_changed";
    public const string HotelRenamed = "hotel.renamed";
}

/// <summary>Черга сервісу-споживача з її bindings.</summary>
public sealed record QueueDefinition(string Name, params string[] Bindings)
{
    public string DeadLetterQueue => $"{Name}.dlq";
}

/// <summary>
/// Декларативна топологія брокера (оголошується під час старту; повторне оголошення безпечне):
/// <code>
/// catalog-events (topic, durable)
///   ├─ room_type.*     → bookings.catalog-sync ──x-dead-letter──┐
///   ├─ hotel.renamed   → bookings.catalog-sync                   ├─► catalog-events.dlx (direct) ─► {queue}.dlq
///   └─ hotel.renamed   → reviews.catalog-sync  ──x-dead-letter──┘
/// </code>
/// Окрема черга на кожен сервіс-споживач (fan-out між сервісами, competing consumers між репліками одного сервісу).
/// DLX типу direct з x-dead-letter-routing-key = ім'я черги: відхилене повідомлення потрапляє лише в DLQ своєї черги.
/// </summary>
public static class CatalogTopology
{
    public const string Exchange = "catalog-events";
    public const string DeadLetterExchange = "catalog-events.dlx";

    public static readonly QueueDefinition BookingsSync = new("bookings.catalog-sync", "room_type.*", RoutingKeys.HotelRenamed);
    public static readonly QueueDefinition ReviewsSync = new("reviews.catalog-sync", RoutingKeys.HotelRenamed);

    /// <summary>Exchanges (для publisher'а — достатньо цього).</summary>
    public static async Task DeclareExchangesAsync(IChannel channel, CancellationToken ct)
    {
        await channel.ExchangeDeclareAsync(Exchange, ExchangeType.Topic, durable: true, autoDelete: false, cancellationToken: ct);
        await channel.ExchangeDeclareAsync(DeadLetterExchange, ExchangeType.Direct, durable: true, autoDelete: false, cancellationToken: ct);
    }

    /// <summary>Exchanges + durable-черга споживача з DLX + DLQ + bindings.</summary>
    public static async Task DeclareQueueAsync(IChannel channel, QueueDefinition queue, CancellationToken ct)
    {
        await DeclareExchangesAsync(channel, ct);

        await channel.QueueDeclareAsync(queue.Name, durable: true, exclusive: false, autoDelete: false,
            arguments: new Dictionary<string, object?>
            {
                ["x-dead-letter-exchange"] = DeadLetterExchange,
                ["x-dead-letter-routing-key"] = queue.Name
            }, cancellationToken: ct);
        foreach (var binding in queue.Bindings)
            await channel.QueueBindAsync(queue.Name, Exchange, binding, cancellationToken: ct);

        await channel.QueueDeclareAsync(queue.DeadLetterQueue, durable: true, exclusive: false, autoDelete: false, cancellationToken: ct);
        await channel.QueueBindAsync(queue.DeadLetterQueue, DeadLetterExchange, queue.Name, cancellationToken: ct);
    }
}
