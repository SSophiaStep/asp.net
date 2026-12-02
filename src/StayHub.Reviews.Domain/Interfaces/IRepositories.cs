using MongoDB.Bson;
using StayHub.Reviews.Domain.Entities;

namespace StayHub.Reviews.Domain.Interfaces;

/// <summary>
/// Репозиторій агрегату Review (реалізація — Infrastructure, MongoDB Driver).
/// UpdateAsync/DeleteAsync застосовуються лише до документа з очікуваною Version (optimistic concurrency).
/// </summary>
public interface IReviewRepository
{
    Task<Review?> GetByIdAsync(ObjectId id, CancellationToken ct = default);

    /// <summary>Чи залишав гість відгук про цей готель (одне правило — один відгук на готель).</summary>
    Task<bool> ExistsAsync(long hotelId, long guestId, CancellationToken ct = default);

    Task<bool> ExistsForBookingAsync(long bookingId, CancellationToken ct = default);
    Task AddAsync(Review review, CancellationToken ct = default);
    Task UpdateAsync(Review review, CancellationToken ct = default);
    Task DeleteAsync(ObjectId id, int expectedVersion, CancellationToken ct = default);

    /// <summary>Денормалізація: оновити hotelName в усіх відгуках готелю (подія HotelRenamed).</summary>
    Task<long> RenameHotelAsync(long hotelId, string hotelName, CancellationToken ct = default);
}

public interface IDiscussionRepository
{
    Task<Discussion?> GetByIdAsync(ObjectId id, CancellationToken ct = default);
    Task AddAsync(Discussion discussion, CancellationToken ct = default);
    Task UpdateAsync(Discussion discussion, CancellationToken ct = default);
}

public interface IMessageRepository
{
    Task AddAsync(Message message, CancellationToken ct = default);
}
