using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;
using StayHub.Messaging;
using StayHub.Reviews.Infrastructure.Persistence;

namespace StayHub.Reviews.Infrastructure.Messaging;

/// <summary>
/// Лаб. 08: Каталог перейменував готель → оновити денормалізовану назву (hotelName) в усіх відгуках
/// і обговореннях готелю (політика дублювання Лаб. 01; джерело істини — Каталог).
/// <para>
/// Ідемпотентність без multi-document транзакцій (MongoDB у dev-контейнері — standalone, без replica set):
/// 1) якщо EventId вже є в processed_events (унікальний _id) — пропуск;
/// 2) UpdateMany з умовою hotelNameSyncedAt &lt; OccurredAt — сам по собі ідемпотентний і захищає від
///    подій, що прийшли не по порядку (старіша подія не перезапише новішу назву);
/// 3) запис EventId у processed_events. Падіння між 2 і 3 → повторна доставка повторить безпечний крок 2.
/// </para>
/// </summary>
public sealed class HotelRenamedHandler(MongoDbContext context, ILogger<HotelRenamedHandler> logger)
    : IIntegrationEventHandler<HotelRenamedEvent>
{
    public const string ProcessedEventsCollection = "processed_events";
    public const string SyncedAtField = "hotelNameSyncedAt";

    public async Task HandleAsync(HotelRenamedEvent e, CancellationToken ct)
    {
        var processed = context.Raw(ProcessedEventsCollection);
        var id = e.EventId.ToString();
        if (await processed.Find(new BsonDocument("_id", id)).AnyAsync(ct))
        {
            logger.LogInformation("Duplicate event {EventId} skipped ({EventType}, hotel {HotelId})", e.EventId, nameof(HotelRenamedEvent), e.HotelId);
            return;
        }

        var filter = Builders<BsonDocument>.Filter.And(
            Builders<BsonDocument>.Filter.Eq("hotelId", e.HotelId),
            Builders<BsonDocument>.Filter.Or(
                Builders<BsonDocument>.Filter.Exists(SyncedAtField, false),
                Builders<BsonDocument>.Filter.Lt(SyncedAtField, e.OccurredAt)));
        var update = Builders<BsonDocument>.Update
            .Set("hotelName", e.NewName)
            .Set(SyncedAtField, e.OccurredAt);

        var reviews = await context.Raw(MongoDbContext.ReviewsCollection).UpdateManyAsync(filter, update, cancellationToken: ct);
        var discussions = await context.Raw(MongoDbContext.DiscussionsCollection).UpdateManyAsync(filter, update, cancellationToken: ct);

        try
        {
            await processed.InsertOneAsync(new BsonDocument
            {
                ["_id"] = id, ["eventType"] = nameof(HotelRenamedEvent), ["occurredAt"] = e.OccurredAt, ["processedAt"] = DateTime.UtcNow
            }, cancellationToken: ct);
        }
        catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            logger.LogInformation("Event {EventId} was processed concurrently by another consumer", e.EventId);
        }

        logger.LogInformation("Hotel {HotelId} renamed '{OldName}' -> '{NewName}': {Reviews} review(s), {Discussions} discussion(s) updated (event {EventId})",
            e.HotelId, e.OldName, e.NewName, reviews.ModifiedCount, discussions.ModifiedCount, e.EventId);
    }
}
