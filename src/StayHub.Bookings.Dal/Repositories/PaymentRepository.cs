using Dapper;
using Microsoft.Data.SqlClient;
using StayHub.Bookings.Dal.Abstractions;
using StayHub.Bookings.Dal.Infrastructure;
using StayHub.Bookings.Domain.Exceptions;
using StayHub.Bookings.Domain.Models;

namespace StayHub.Bookings.Dal.Repositories;

/// <summary>Платежі (ADO.NET + Dapper). CRUD — з BaseDapperRepository, тут лише специфічні запити.</summary>
public sealed class PaymentRepository : BaseDapperRepository<Payment>, IPaymentRepository
{
    public PaymentRepository(SqlConnection connection, Func<SqlTransaction?> currentTransaction)
        : base(connection, currentTransaction, "dbo.Payments") { }

    public override Task<long> AddAsync(Payment entity, CancellationToken ct = default)
        => TranslateAsync(() => Connection.ExecuteScalarAsync<long>(Command("""
            INSERT INTO dbo.Payments (BookingId, Amount, Method, ExternalTransactionId, CreatedBy)
            OUTPUT INSERTED.Id
            VALUES (@BookingId, @Amount, @Method, @ExternalTransactionId, @CreatedBy)
            """, new
        {
            entity.BookingId,
            entity.Amount,
            entity.Method,
            entity.ExternalTransactionId,
            CreatedBy = entity.CreatedBy ?? "api"
        }, ct)));

    /// <summary>Фінансові записи незмінні: видалення платежу заборонене бізнес-правилом.</summary>
    public override Task<bool> DeleteAsync(long id, CancellationToken ct = default)
        => throw new BusinessConflictException("Payments are immutable and cannot be deleted");

    public Task<IReadOnlyList<Payment>> GetByBookingAsync(long bookingId, CancellationToken ct = default)
        => TranslateAsync(async () => (IReadOnlyList<Payment>)(await Connection.QueryAsync<Payment>(Command("""
            SELECT Id, BookingId, Amount, Method, ExternalTransactionId, PaidAt, CreatedBy
            FROM dbo.Payments
            WHERE BookingId = @BookingId
            ORDER BY PaidAt, Id
            """, new { BookingId = bookingId }, ct))).AsList());

    /// <summary>Сума сплаченого (індекс IX_Payments_BookingId INCLUDE(Amount)).</summary>
    public Task<decimal> GetPaidAmountAsync(long bookingId, CancellationToken ct = default)
        => TranslateAsync(() => Connection.ExecuteScalarAsync<decimal>(Command(
            "SELECT ISNULL(SUM(Amount), 0) FROM dbo.Payments WHERE BookingId = @BookingId",
            new { BookingId = bookingId }, ct)));

    /// <summary>Пошук за ключем ідемпотентності (UX_Payments_ExternalTransactionId).</summary>
    public Task<Payment?> GetByExternalIdAsync(string externalTransactionId, CancellationToken ct = default)
        => TranslateAsync(() => Connection.QuerySingleOrDefaultAsync<Payment>(Command("""
            SELECT Id, BookingId, Amount, Method, ExternalTransactionId, PaidAt, CreatedBy
            FROM dbo.Payments
            WHERE ExternalTransactionId = @ExternalTransactionId
            """, new { ExternalTransactionId = externalTransactionId }, ct)));
}
