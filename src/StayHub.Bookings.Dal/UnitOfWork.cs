using System.Data;
using Microsoft.Data.SqlClient;
using StayHub.Bookings.Dal.Abstractions;
using StayHub.Bookings.Dal.Repositories;

namespace StayHub.Bookings.Dal;

/// <summary>
/// Unit of Work на ADO.NET: ОДНЕ з'єднання на весь HTTP-запит (реєструється як Scoped) і
/// ОДНА транзакція, спільна для всіх репозиторіїв. Гарантує Commit або Rollback.
/// <para>
/// Рівень ізоляції за замовчуванням — READ COMMITTED. У БД увімкнено READ_COMMITTED_SNAPSHOT
/// (Лаб. 01), тому читачі не блокують записувачів. Там, де потрібна гарантія від гонок
/// (оплата, перевірка доступності номера), використовується точкове блокування рядка (UPDLOCK),
/// а не підвищення ізоляції всієї транзакції до SERIALIZABLE: вищий рівень = менше аномалій,
/// але більше блокувань і ризик взаємоблокувань (deadlock).
/// </para>
/// </summary>
public sealed class UnitOfWork : IUnitOfWork
{
    private readonly SqlConnection _connection;
    private SqlTransaction? _transaction;

    public UnitOfWork(string connectionString)
    {
        _connection = new SqlConnection(connectionString);

        // усі репозиторії отримують ОДНЕ з'єднання і доступ до ПОТОЧНОЇ транзакції
        Guests = new GuestRepository(_connection, () => _transaction);
        Rooms = new RoomRepository(_connection, () => _transaction);
        Bookings = new BookingRepository(_connection, () => _transaction);
        Payments = new PaymentRepository(_connection, () => _transaction);
    }

    public IGuestRepository Guests { get; }
    public IRoomRepository Rooms { get; }
    public IBookingRepository Bookings { get; }
    public IPaymentRepository Payments { get; }

    public bool HasActiveTransaction => _transaction is not null;

    public async Task BeginTransactionAsync(IsolationLevel level = IsolationLevel.ReadCommitted,
        CancellationToken ct = default)
    {
        if (_transaction is not null)
            throw new InvalidOperationException("A transaction is already in progress");

        if (_connection.State != ConnectionState.Open)
            await _connection.OpenAsync(ct);

        _transaction = (SqlTransaction)await _connection.BeginTransactionAsync(level, ct);
    }

    public async Task CommitAsync(CancellationToken ct = default)
    {
        if (_transaction is null)
            throw new InvalidOperationException("No active transaction to commit");

        try
        {
            await _transaction.CommitAsync(ct);
        }
        finally
        {
            await _transaction.DisposeAsync();
            _transaction = null;
        }
    }

    public async Task RollbackAsync(CancellationToken ct = default)
    {
        if (_transaction is null) return;

        try
        {
            // Якщо процедура з XACT_ABORT ON уже відкотила транзакцію на сервері,
            // SqlTransaction стає «zombie» (Connection == null) — повторний Rollback не потрібен.
            if (_transaction.Connection is not null)
                await _transaction.RollbackAsync(CancellationToken.None);   // відкат не скасовуємо
        }
        finally
        {
            await _transaction.DisposeAsync();
            _transaction = null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_transaction is not null)
        {
            await _transaction.DisposeAsync();   // незафіксована транзакція відкочується
            _transaction = null;
        }
        await _connection.DisposeAsync();        // з'єднання повертається в пул
    }
}
