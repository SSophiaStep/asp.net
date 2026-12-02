using System.Data;

namespace StayHub.Bookings.Dal.Abstractions;

/// <summary>
/// Unit of Work: одне з'єднання на HTTP-запит (Scoped) і одна спільна транзакція
/// для всіх репозиторіїв бізнес-операції. Аналог IUnitOfWork з eShop (Ordering.Domain/SeedWork).
/// </summary>
public interface IUnitOfWork : IAsyncDisposable
{
    IGuestRepository Guests { get; }
    IRoomRepository Rooms { get; }
    IBookingRepository Bookings { get; }
    IPaymentRepository Payments { get; }

    bool HasActiveTransaction { get; }

    Task BeginTransactionAsync(IsolationLevel level = IsolationLevel.ReadCommitted, CancellationToken ct = default);
    Task CommitAsync(CancellationToken ct = default);
    Task RollbackAsync(CancellationToken ct = default);
}
