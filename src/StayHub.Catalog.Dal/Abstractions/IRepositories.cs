using Ardalis.Specification;
using StayHub.Catalog.Domain.Entities;

namespace StayHub.Catalog.Dal.Abstractions;

/// <summary>
/// Async Generic Repository — той самий контракт, що в Лаб. 02, але реалізований на EF Core (DbSet&lt;T&gt;).
/// Методи, що звертаються до БД, — асинхронні; Update/Delete лише змінюють стан у контексті.
/// ListAsync/CountAsync приймають специфікацію (Specification pattern).
/// </summary>
public interface IGenericRepository<T> where T : class
{
    Task<T?> GetByIdAsync(int id, CancellationToken ct = default);
    Task<IReadOnlyList<T>> GetAllAsync(CancellationToken ct = default);
    Task AddAsync(T entity, CancellationToken ct = default);
    void Update(T entity);
    void Delete(T entity);
    Task<int> SaveChangesAsync(CancellationToken ct = default);

    Task<IReadOnlyList<T>> ListAsync(ISpecification<T> specification, CancellationToken ct = default);

    /// <summary>Кількість записів за критеріями специфікації (сортування й пагінація ігноруються).</summary>
    Task<int> CountAsync(ISpecification<T> specification, CancellationToken ct = default);
}

/// <summary>Готелі — EAGER LOADING (Include/ThenInclude одним запитом).</summary>
public interface IHotelRepository : IGenericRepository<Hotel>
{
    Task<Hotel?> GetWithDetailsAsync(int id, bool asTracking = false, CancellationToken ct = default);
    Task<bool> ExistsBySlugAsync(string slug, int? excludeId = null, CancellationToken ct = default);
}

/// <summary>Типи номерів — EXPLICIT LOADING (пов'язані дані окремим запитом лише за потреби).</summary>
public interface IRoomTypeRepository : IGenericRepository<RoomType>
{
    /// <summary>Тип номера (1-й запит) + зручності з довідником (2-й запит).</summary>
    Task<RoomType?> GetWithAmenitiesAsync(int id, CancellationToken ct = default);

    /// <summary>Тип номера (1-й запит) + номери (2-й запит) — для додавання/деактивації номерів.</summary>
    Task<RoomType?> GetWithRoomsAsync(int id, CancellationToken ct = default);

    Task<bool> RoomNumberExistsInHotelAsync(int hotelId, string roomNumber, CancellationToken ct = default);
}

/// <summary>Статистика використання зручності (результат LINQ-групування M:N).</summary>
public sealed record AmenityUsage(int AmenityId, string Code, string Name, int RoomTypesCount, DateTime? LastAddedAt);

/// <summary>Проміжна сутність M:N — LINQ to Entities через RoomTypeAmenity та її власне поле AddedAt.</summary>
public interface IRoomTypeAmenityRepository : IGenericRepository<RoomTypeAmenity>
{
    /// <summary>Типи номерів, куди зручність додано починаючи з дати (нові спочатку).</summary>
    Task<IReadOnlyList<RoomTypeAmenity>> GetRecentlyAddedAsync(string amenityCode, DateTime since,
        CancellationToken ct = default);

    /// <summary>Скільки типів номерів має кожну зручність (GROUP BY на рівні БД).</summary>
    Task<IReadOnlyList<AmenityUsage>> GetUsageAsync(CancellationToken ct = default);
}

/// <summary>Unit of Work: усі репозиторії над одним DbContext; зміни потрапляють у БД одним SaveChangesAsync.</summary>
public interface IUnitOfWork
{
    IHotelRepository Hotels { get; }
    IRoomTypeRepository RoomTypes { get; }
    IRoomTypeAmenityRepository RoomTypeAmenities { get; }
    IGenericRepository<Amenity> Amenities { get; }
    IGenericRepository<Room> Rooms { get; }

    Task<int> SaveChangesAsync(CancellationToken ct = default);
}
