using MongoDB.Bson;
using MongoDB.Driver;
using StayHub.Reviews.Domain.Entities;
using StayHub.Reviews.Domain.Exceptions;
using StayHub.Reviews.Domain.Interfaces;

namespace StayHub.Reviews.Infrastructure.Persistence;

/// <summary>
/// Репозиторій відгуків на MongoDB Driver. Optimistic concurrency: ReplaceOne/DeleteOne з фільтром
/// { _id, version } — якщо документ уже змінили (version інша), MatchedCount = 0 → ConflictException (409).
/// </summary>
public sealed class ReviewRepository(MongoDbContext context) : IReviewRepository
{
    private readonly IMongoCollection<Review> _reviews = context.Reviews;

    public async Task<Review?> GetByIdAsync(ObjectId id, CancellationToken ct = default)
        => await _reviews.Find(r => r.Id == id).FirstOrDefaultAsync(ct);

    public Task<bool> ExistsAsync(long hotelId, long guestId, CancellationToken ct = default)
        => _reviews.Find(r => r.HotelId == hotelId && r.Author.GuestId == guestId).AnyAsync(ct);

    public Task<bool> ExistsForBookingAsync(long bookingId, CancellationToken ct = default)
        => _reviews.Find(r => r.BookingId == bookingId).AnyAsync(ct);

    public Task AddAsync(Review review, CancellationToken ct = default)
        => _reviews.InsertOneAsync(review, cancellationToken: ct);

    public async Task UpdateAsync(Review review, CancellationToken ct = default)
    {
        var expectedVersion = review.Version;
        review.BumpVersion();
        var result = await _reviews.ReplaceOneAsync(
            VersionFilter.For<Review>(review.Id, expectedVersion), review, cancellationToken: ct);

        if (result.MatchedCount == 0)
        {
            review.RollbackVersion(expectedVersion);
            throw await ResolveMissAsync(review.Id, ct);
        }
    }

    public async Task DeleteAsync(ObjectId id, int expectedVersion, CancellationToken ct = default)
    {
        var result = await _reviews.DeleteOneAsync(VersionFilter.For<Review>(id, expectedVersion), ct);
        if (result.DeletedCount == 0) throw await ResolveMissAsync(id, ct);
    }

    public async Task<long> RenameHotelAsync(long hotelId, string hotelName, CancellationToken ct = default)
    {
        var update = Builders<Review>.Update
            .Set(r => r.HotelName, hotelName)
            .Set(r => r.UpdatedAt, DateTime.UtcNow)
            .Inc(r => r.Version, 1);
        var result = await _reviews.UpdateManyAsync(r => r.HotelId == hotelId && r.HotelName != hotelName, update,
            cancellationToken: ct);
        return result.ModifiedCount;
    }

    /// <summary>Документ не знайдено за {_id, version}: або видалений (404), або змінений іншим запитом (409).</summary>
    private async Task<Exception> ResolveMissAsync(ObjectId id, CancellationToken ct)
        => await _reviews.Find(r => r.Id == id).AnyAsync(ct)
            ? new ConflictException($"Review {id} was modified by another request. Reload and retry.")
            : NotFoundException.For("Review", id);
}

public sealed class DiscussionRepository(MongoDbContext context) : IDiscussionRepository
{
    private readonly IMongoCollection<Discussion> _discussions = context.Discussions;

    public async Task<Discussion?> GetByIdAsync(ObjectId id, CancellationToken ct = default)
        => await _discussions.Find(d => d.Id == id).FirstOrDefaultAsync(ct);

    public Task AddAsync(Discussion discussion, CancellationToken ct = default)
        => _discussions.InsertOneAsync(discussion, cancellationToken: ct);

    public async Task UpdateAsync(Discussion discussion, CancellationToken ct = default)
    {
        var expectedVersion = discussion.Version;
        discussion.BumpVersion();
        var result = await _discussions.ReplaceOneAsync(
            VersionFilter.For<Discussion>(discussion.Id, expectedVersion), discussion, cancellationToken: ct);

        if (result.MatchedCount == 0)
        {
            discussion.RollbackVersion(expectedVersion);
            throw await _discussions.Find(d => d.Id == discussion.Id).AnyAsync(ct)
                ? new ConflictException($"Discussion {discussion.Id} was modified by another request. Reload and retry.")
                : NotFoundException.For("Discussion", discussion.Id);
        }
    }
}

public sealed class MessageRepository(MongoDbContext context) : IMessageRepository
{
    public Task AddAsync(Message message, CancellationToken ct = default)
        => context.Messages.InsertOneAsync(message, cancellationToken: ct);
}

/// <summary>
/// Фільтр optimistic concurrency { _id, version }. Документи, створені скриптами Лаб. 01, ще не мають поля
/// version — для них очікувана версія 0 означає «поле відсутнє».
/// </summary>
internal static class VersionFilter
{
    public static FilterDefinition<T> For<T>(ObjectId id, int expectedVersion) where T : Domain.Common.BaseEntity
    {
        var f = Builders<T>.Filter;
        var version = f.Eq(e => e.Version, expectedVersion);
        if (expectedVersion == 0) version |= f.Exists(e => e.Version, false);
        return f.Eq(e => e.Id, id) & version;
    }
}
