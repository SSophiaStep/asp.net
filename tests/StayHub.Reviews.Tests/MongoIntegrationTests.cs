using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;
using StayHub.Reviews.Domain.Entities;
using StayHub.Reviews.Domain.Exceptions;
using StayHub.Reviews.Domain.ValueObjects;
using StayHub.Reviews.Infrastructure.Persistence;
using StayHub.Reviews.Infrastructure.Seeding;

namespace StayHub.Reviews.Tests;

/// <summary>
/// Інтеграційні тести з реальною MongoDB. Запускаються, якщо задано STAYHUB_TEST_MONGO,
/// напр. $env:STAYHUB_TEST_MONGO="mongodb://localhost:27017". Кожен тест — окрема тимчасова база.
/// </summary>
public sealed class MongoIntegrationTests : IAsyncLifetime
{
    private static readonly string? ConnectionString = Environment.GetEnvironmentVariable("STAYHUB_TEST_MONGO");
    private readonly string _dbName = $"stayhub_reviews_test_{Guid.NewGuid():N}";
    private MongoDbContext? _context;

    private MongoDbContext Context => _context!;

    public async Task InitializeAsync()
    {
        if (ConnectionString is null) return;
        var options = Options.Create(new MongoDbOptions { ConnectionString = ConnectionString, DatabaseName = _dbName });
        _context = new MongoDbContext(options);
        await new IndexCreationService(_context, options, NullLogger<IndexCreationService>.Instance).StartAsync(default);
    }

    public async Task DisposeAsync()
    {
        if (_context is not null) await _context.Client.DropDatabaseAsync(_dbName);
    }

    [SkippableFact]
    public async Task Document_has_lab01_structure_camelCase_without_dotnet_fields()
    {
        Skip.If(ConnectionString is null, "STAYHUB_TEST_MONGO is not set");
        var review = new Review(1, "Готель", new Author(4, "John Smith", "GB"), new Rating(5), "Текст",
            bookingId: 5, stay: new StayPeriod(new DateTime(2026, 11, 1), new DateTime(2026, 11, 5)));
        review.AddComment("Готель", CommentKind.HotelReply, "Дякуємо");
        await new ReviewRepository(Context).AddAsync(review);

        var raw = await Context.Raw(MongoDbContext.ReviewsCollection).Find(new BsonDocument("_id", review.Id)).SingleAsync();

        Assert.Equal(5, raw["rating"].AsInt32);                                          // Rating VO → int
        Assert.Equal("published", raw["status"].AsString);                               // enum → camelCase
        Assert.Equal(4, raw["author"]["guestId"].ToInt64());
        Assert.Equal("hotelReply", raw["comments"][0]["kind"].AsString);
        Assert.True(raw["stay"].AsBsonDocument.Contains("checkIn"));
        Assert.False(raw.Contains("photos"));                                            // порожні поля не пишуться
        Assert.DoesNotContain(raw.Names, n => n.StartsWith('_') && n != "_id" || char.IsUpper(n[0]));

        var loaded = await new ReviewRepository(Context).GetByIdAsync(review.Id);
        Assert.Equal(review.Author, loaded!.Author);
        Assert.Single(loaded.Comments);
        Assert.Equal(4, loaded.Stay!.Nights);
    }

    [SkippableFact]
    public async Task Concurrent_update_with_stale_version_throws_Conflict()
    {
        Skip.If(ConnectionString is null, "STAYHUB_TEST_MONGO is not set");
        var repo = new ReviewRepository(Context);
        var review = new Review(1, "Готель", new Author(1, "Олена"), new Rating(4), "Текст");
        await repo.AddAsync(review);

        var copyA = await repo.GetByIdAsync(review.Id);
        var copyB = await repo.GetByIdAsync(review.Id);
        copyA!.MarkHelpful();
        await repo.UpdateAsync(copyA);                                                   // version 0 → 1
        copyB!.MarkHelpful();

        await Assert.ThrowsAsync<ConflictException>(() => repo.UpdateAsync(copyB));       // очікувала 0, а вже 1
    }

    [SkippableFact]
    public async Task Unique_index_rejects_second_review_of_same_guest_for_hotel()
    {
        Skip.If(ConnectionString is null, "STAYHUB_TEST_MONGO is not set");
        var repo = new ReviewRepository(Context);
        await repo.AddAsync(new Review(1, "Готель", new Author(9, "Гість"), new Rating(4), "Перший"));

        var ex = await Assert.ThrowsAsync<MongoWriteException>(() =>
            repo.AddAsync(new Review(1, "Готель", new Author(9, "Гість"), new Rating(2), "Другий")));
        Assert.Equal(ServerErrorCategory.DuplicateKey, ex.WriteError.Category);
    }

    [SkippableFact]
    public async Task Seeding_is_idempotent_and_queries_use_pipeline()
    {
        Skip.If(ConnectionString is null, "STAYHUB_TEST_MONGO is not set");
        var reviews = new ReviewSeeder(Context, NullLogger<ReviewSeeder>.Instance);
        var discussions = new DiscussionSeeder(Context, NullLogger<DiscussionSeeder>.Instance);
        await reviews.SeedAsync();
        await discussions.SeedAsync();
        var count = await Context.Reviews.CountDocumentsAsync(FilterDefinition<Review>.Empty);

        await reviews.SeedAsync();                                                       // повторний запуск
        await discussions.SeedAsync();
        Assert.Equal(count, await Context.Reviews.CountDocumentsAsync(FilterDefinition<Review>.Empty));

        var mapper = new AutoMapper.MapperConfiguration(c => c.AddMaps(typeof(Application.DependencyInjection).Assembly),
            NullLoggerFactory.Instance).CreateMapper();
        var queries = new ReviewQueries(Context, mapper);

        var page2 = await queries.GetListAsync(new Application.Common.Interfaces.ReviewFilter(
            null, "published", null, null, null, "newest", 2, 5), default);
        Assert.Equal(5, page2.Items.Count);
        Assert.Equal(count - 1, page2.TotalCount);                                        // один відгук прихований

        var rating = await queries.GetHotelRatingAsync(1, default);
        Assert.Equal(4.5, rating!.AverageRating);
        Assert.Equal(2, rating.ReviewsCount);

        var feed = await queries.GetFeedAsync(null, null, 10, default);
        var next = await queries.GetFeedAsync(null, feed.NextCursor, 10, default);
        Assert.Empty(feed.Items.Select(i => i.Id).Intersect(next.Items.Select(i => i.Id)));

        var search = await queries.GetListAsync(new Application.Common.Interfaces.ReviewFilter(
            null, "published", null, "сніданок", null, "newest", 1, 10), default);
        Assert.NotEmpty(search.Items);                                                    // $text: повнотекстовий пошук
        Assert.All(search.Items, i => Assert.Contains("сніданок", (i.Title + " " + i.Text).ToLowerInvariant()));
    }
}
