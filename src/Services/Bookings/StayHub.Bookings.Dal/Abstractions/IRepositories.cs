using StayHub.Bookings.Domain.Models;

namespace StayHub.Bookings.Dal.Abstractions;

/// <summary>
/// Узагальнений CRUD-контракт. Реалізується один раз у BaseDapperRepository&lt;T&gt;;
/// конкретні інтерфейси додають лише вузькоспеціалізовані запити.
/// </summary>
public interface IGenericRepository<T> where T : class
{
    Task<T?> GetByIdAsync(long id, CancellationToken ct = default);
    Task<IReadOnlyList<T>> GetAllAsync(CancellationToken ct = default);
    Task<long> AddAsync(T entity, CancellationToken ct = default);
    Task<bool> DeleteAsync(long id, CancellationToken ct = default);
}

/// <summary>
/// Гості — реалізація на ЧИСТОМУ ADO.NET (GuestRepository).
/// Свідомо НЕ успадковує IGenericRepository: демонструє ручну роботу з SqlCommand/SqlDataReader.
/// </summary>
public interface IGuestRepository
{
    Task<Guest?> GetByIdAsync(long id, CancellationToken ct = default);
    Task<Guest?> GetByEmailAsync(string email, CancellationToken ct = default);
    Task<PagedResult<Guest>> SearchAsync(string? term, int page, int pageSize, CancellationToken ct = default);
    Task<Guest> CreateAsync(Guest guest, CancellationToken ct = default);

    /// <summary>Оновлення з оптимістичною конкурентністю. null у expectedRowVersion — без перевірки.</summary>
    Task<Guest> UpdateAsync(Guest guest, byte[]? expectedRowVersion, CancellationToken ct = default);

    Task<bool> SoftDeleteAsync(long id, CancellationToken ct = default);
}

/// <summary>Локальна копія довідника номерів (Dapper).</summary>
public interface IRoomRepository : IGenericRepository<Room>
{
    Task<IReadOnlyList<Room>> GetByIdsAsync(IEnumerable<long> ids, CancellationToken ct = default);

    /// <summary>Вільні активні номери на період (немає перетину з активними бронюваннями).</summary>
    Task<IReadOnlyList<Room>> GetAvailableAsync(DateTime checkIn, DateTime checkOut, int minCapacity,
        long? hotelId, CancellationToken ct = default);

    /// <summary>Створити/оновити копію номера (обробник подій RoomCreated/RoomUpdated з Каталогу).</summary>
    Task UpsertAsync(Room room, CancellationToken ct = default);
}

/// <summary>Агрегат «Бронювання» (Dapper + збережувані процедури з Лаб. 01).</summary>
public interface IBookingRepository : IGenericRepository<Booking>
{
    /// <summary>Бронювання + деталі (1:1) + номери (M:N) одним запитом (multi-mapping).</summary>
    Task<Booking?> GetWithDetailsAsync(long id, CancellationToken ct = default);

    /// <summary>Читання з блокуванням рядка до кінця транзакції (UPDLOCK) — песимістичний підхід.</summary>
    Task<Booking?> GetForUpdateAsync(long id, CancellationToken ct = default);

    Task<PagedResult<Booking>> GetPagedAsync(long? guestId, string? status, DateTime? checkInFrom, DateTime? checkInTo,
        int page, int pageSize, CancellationToken ct = default);

    Task<IReadOnlyList<BookingStatusChange>> GetHistoryAsync(long bookingId, CancellationToken ct = default);

    /// <summary>Лаб. 09: оновити деталі бронювання (PUT). Перевірка RowVersion; false — конфлікт конкурентності.</summary>
    Task<bool> UpdateDetailsAsync(long bookingId, BookingDetails details, string? updatedBy, byte[]? expectedRowVersion,
        CancellationToken ct = default);

    /// <summary>usp_Booking_ChangeStatus — перевірка переходу, історія, RowVersion. Повертає новий RowVersion.</summary>
    Task<byte[]> ChangeStatusAsync(long bookingId, string newStatus, string? changedBy, string? reason,
        byte[]? expectedRowVersion, CancellationToken ct = default);
}

/// <summary>Платежі (Dapper).</summary>
public interface IPaymentRepository : IGenericRepository<Payment>
{
    Task<IReadOnlyList<Payment>> GetByBookingAsync(long bookingId, CancellationToken ct = default);
    Task<decimal> GetPaidAmountAsync(long bookingId, CancellationToken ct = default);
    Task<Payment?> GetByExternalIdAsync(string externalTransactionId, CancellationToken ct = default);
}
