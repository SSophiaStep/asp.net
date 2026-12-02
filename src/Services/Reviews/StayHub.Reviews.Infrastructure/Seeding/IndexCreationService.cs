using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;
using StayHub.Reviews.Infrastructure.Persistence;

namespace StayHub.Reviews.Infrastructure.Seeding;

/// <summary>
/// Створює індекси під час старту (IHostedService). Визначення — у коді; повторне створення наявного
/// індексу безпечне (MongoDB його не дублює). Імена й параметри збігаються з init.js Лаб. 01, тому
/// сервіс сумісний з базою, розгорнутою скриптами Лаб. 01.
/// </summary>
public sealed class IndexCreationService(
    MongoDbContext context,
    IOptions<MongoDbOptions> options,
    ILogger<IndexCreationService> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken ct)
    {
        if (!options.Value.InitializeOnStartup) return;

        var reviews = context.Raw(MongoDbContext.ReviewsCollection);
        var discussions = context.Raw(MongoDbContext.DiscussionsCollection);
        var messages = context.Raw(MongoDbContext.MessagesCollection);
        var keys = Builders<BsonDocument>.IndexKeys;

        var definitions = new (IMongoCollection<BsonDocument> Collection, CreateIndexModel<BsonDocument> Model)[]
        {
            // складений: «опубліковані відгуки готелю, нові спочатку» (список, пагінація)
            (reviews, new(keys.Ascending("hotelId").Ascending("status").Descending("createdAt"),
                new CreateIndexOptions { Name = "ix_reviews_hotel_status_created" })),
            // складений: фільтр/сортування за оцінкою
            (reviews, new(keys.Ascending("hotelId").Descending("rating"),
                new CreateIndexOptions { Name = "ix_reviews_hotel_rating" })),
            // відгуки гостя; оновлення author.displayName подією GuestUpdated
            (reviews, new(keys.Ascending("author.guestId"),
                new CreateIndexOptions { Name = "ix_reviews_author" })),
            // UNIQUE: один відгук від гостя на готель (цілісність даних)
            (reviews, new(keys.Ascending("hotelId").Ascending("author.guestId"),
                new CreateIndexOptions { Name = "ux_reviews_hotel_author", Unique = true })),
            // UNIQUE (partial): один відгук на одне бронювання
            (reviews, new(keys.Ascending("bookingId"),
                new CreateIndexOptions<BsonDocument>
                {
                    Name = "ux_reviews_booking", Unique = true,
                    PartialFilterExpression = Builders<BsonDocument>.Filter.Exists("bookingId")
                })),
            // TEXT: повнотекстовий пошук по title/text (language_override — як у Лаб. 01, бо "uk" не підтримується)
            (reviews, new(keys.Text("title").Text("text"),
                new CreateIndexOptions
                {
                    Name = "tx_reviews_text", DefaultLanguage = "none", LanguageOverride = "textSearchLanguage",
                    Weights = new BsonDocument { { "title", 3 }, { "text", 1 } }
                })),
            // SPARSE: лише документи, де є photos
            (reviews, new(keys.Ascending("photos"),
                new CreateIndexOptions { Name = "ix_reviews_photos", Sparse = true })),

            (discussions, new(keys.Ascending("hotelId").Descending("lastActivityAt"),
                new CreateIndexOptions { Name = "ix_discussions_hotel_activity" })),
            (discussions, new(keys.Ascending("tags"),
                new CreateIndexOptions { Name = "ix_discussions_tags" })),

            // повідомлення гілки в хронологічному порядку (курсор по _id)
            (messages, new(keys.Ascending("discussionId").Ascending("_id"),
                new CreateIndexOptions { Name = "ix_messages_discussion_id" }))
        };

        try
        {
            foreach (var (collection, model) in definitions)
            {
                try
                {
                    await collection.Indexes.CreateOneAsync(model, cancellationToken: ct);
                }
                catch (MongoCommandException ex) when (ex.Code is 85 or 86)    // IndexOptionsConflict / IndexKeySpecsConflict
                {
                    logger.LogWarning("Index {IndexName} already exists with different options: {Error}",
                        model.Options?.Name, ex.Message);
                }
            }
            logger.LogInformation("MongoDB indexes ensured ({Count} definitions)", definitions.Length);
        }
        catch (Exception ex) when (ex is TimeoutException or MongoException)
        {
            // без MongoDB застосунок усе одно стартує; запити повертатимуть 503
            logger.LogError(ex, "Could not create MongoDB indexes — database unavailable");
        }
    }

    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
}
