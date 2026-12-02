using System.Data;
using Microsoft.Data.SqlClient;

namespace StayHub.Bookings.Dal.Infrastructure;

/// <summary>
/// Спільна база всіх репозиторіїв: ОДНЕ з'єднання Unit of Work і доступ до ПОТОЧНОЇ транзакції.
/// Репозиторій не створює і не закриває з'єднання — ним керує UnitOfWork.
/// </summary>
public abstract class RepositoryBase
{
    /// <summary>Таймаут команди (с). Короткий — щоб довгі блокування не «підвішували» запит.</summary>
    public const int CommandTimeoutSeconds = 30;

    protected readonly SqlConnection Connection;
    private readonly Func<SqlTransaction?> _currentTransaction;

    protected RepositoryBase(SqlConnection connection, Func<SqlTransaction?> currentTransaction)
    {
        Connection = connection;
        _currentTransaction = currentTransaction;
    }

    /// <summary>Поточна транзакція Unit of Work (або null, якщо її не розпочато).</summary>
    protected SqlTransaction? Transaction => _currentTransaction();

    protected async Task EnsureOpenAsync(CancellationToken ct)
    {
        if (Connection.State != ConnectionState.Open)
            await Connection.OpenAsync(ct);
    }

    /// <summary>Виконує дію і перетворює SqlException на доменні винятки (B.5).</summary>
    protected static async Task<T> TranslateAsync<T>(Func<Task<T>> action)
    {
        try
        {
            return await action();
        }
        catch (SqlException ex) when (SqlExceptionTranslator.TryTranslate(ex, out var domain))
        {
            throw domain!;
        }
    }

    protected static async Task TranslateAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (SqlException ex) when (SqlExceptionTranslator.TryTranslate(ex, out var domain))
        {
            throw domain!;
        }
    }
}
