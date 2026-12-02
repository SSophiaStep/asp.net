using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;
using StayHub.Messaging;
using StayHub.Reviews.Domain.Entities;
using StayHub.Reviews.Domain.ValueObjects;
using StayHub.Reviews.Infrastructure.Messaging;
using StayHub.Reviews.Infrastructure.Persistence;

namespace StayHub.Reviews.Tests;

/// <summary>Лаб. 08: денормалізована назва готелю оновлюється подією; дублікати й старі події ігноруються (STAYHUB_TEST_MONGO).</summary>
public sealed class HotelRenamedHandlerTests : IAsyncLifetime
{
    private static readonly string? ConnectionString = Environment.GetEnvironmentVariable("STAYHUB_TEST_MONGO");
    private readonly string _dbName = $"stayhub_reviews_events_{Guid.NewGuid():N}";
    private MongoDbContext? _context;

    public Task InitializeAsync()
    {
        if (ConnectionString is not null)
            _context = new MongoDbContext(Options.Create(new MongoDbOptions { ConnectionString = ConnectionString, DatabaseName = _dbName }));
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        if (_context is not null) await _context.Client.DropDatabaseAsync(_dbName);
    }

    [SkippableFact]
    public async Task Rename_updates_all_reviews_once_and_ignores_older_events()
    {
        Skip.If(ConnectionString is null, "STAYHUB_TEST_MONGO is not set");
        var repo = new ReviewRepository(_context!);
        await repo.AddAsync(new Review(7, "Old Name", new Author(1, "A"), new Rating(5), "text"));
        await repo.AddAsync(new Review(7, "Old Name", new Author(2, "B"), new Rating(4), "text"));
        await repo.AddAsync(new Review(8, "Other", new Author(3, "C"), new Rating(3), "text"));
        var handler = new HotelRenamedHandler(_context!, NullLogger<HotelRenamedHandler>.Instance);
        var e = new HotelRenamedEvent(7, "Old Name", "New Name") { OccurredAt = DateTime.UtcNow };

        await handler.HandleAsync(e, default);
        await handler.HandleAsync(e, default);                                // повторна доставка — пропуск
        await handler.HandleAsync(new HotelRenamedEvent(7, "Old Name", "Stale Name") { OccurredAt = e.OccurredAt.AddMinutes(-1) }, default);

        var names = await _context!.Raw(MongoDbContext.ReviewsCollection).Find(new BsonDocument("hotelId", 7L))
            .Project(new BsonDocument("hotelName", 1)).ToListAsync();
        Assert.All(names, d => Assert.Equal("New Name", d["hotelName"].AsString));
        Assert.Equal("Other", (await repo.GetByIdAsync((await _context.Reviews.Find(r => r.HotelId == 8).FirstAsync()).Id))!.HotelName);
        Assert.Equal(2, await _context.Raw(HotelRenamedHandler.ProcessedEventsCollection).CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty));
    }
}
