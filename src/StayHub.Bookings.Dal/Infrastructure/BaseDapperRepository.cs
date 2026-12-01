using Dapper;
using Microsoft.Data.SqlClient;
using StayHub.Bookings.Dal.Abstractions;

namespace StayHub.Bookings.Dal.Infrastructure;

/// <summary>
/// Спільний CRUD на Dapper, написаний один раз. Конкретні репозиторії додають лише свої запити.
/// <para>
/// Ім'я таблиці — КОНСТАНТА з коду (передається в конструктор нащадком), а не вхідні дані
/// користувача, тому його підстановка в текст SQL безпечна. Усі ЗНАЧЕННЯ передаються параметрами.
/// </para>
/// </summary>
public abstract class BaseDapperRepository<T> : RepositoryBase, IGenericRepository<T> where T : class
{
    protected readonly string TableName;
    private readonly bool _softDelete;

    /// <param name="tableName">Ім'я таблиці зі схемою, напр. "dbo.Rooms" (константа).</param>
    /// <param name="softDelete">Таблиця має колонку IsDeleted: читання фільтрує її, видалення — м'яке.</param>
    protected BaseDapperRepository(SqlConnection connection, Func<SqlTransaction?> currentTransaction,
        string tableName, bool softDelete = false)
        : base(connection, currentTransaction)
    {
        TableName = tableName;
        _softDelete = softDelete;
    }

    protected string ActiveFilter => _softDelete ? " AND IsDeleted = 0" : "";

    protected CommandDefinition Command(string sql, object? parameters, CancellationToken ct,
        System.Data.CommandType commandType = System.Data.CommandType.Text)
        => new(sql, parameters, Transaction, CommandTimeoutSeconds, commandType, cancellationToken: ct);

    public virtual Task<T?> GetByIdAsync(long id, CancellationToken ct = default)
        => TranslateAsync(() => Connection.QuerySingleOrDefaultAsync<T>(
            Command($"SELECT * FROM {TableName} WHERE Id = @Id{ActiveFilter}", new { Id = id }, ct)));

    public virtual Task<IReadOnlyList<T>> GetAllAsync(CancellationToken ct = default)
        => TranslateAsync(async () => (IReadOnlyList<T>)(await Connection.QueryAsync<T>(
            Command($"SELECT * FROM {TableName} WHERE 1 = 1{ActiveFilter} ORDER BY Id", null, ct))).AsList());

    /// <summary>Вставка залежить від колонок таблиці — реалізує нащадок.</summary>
    public abstract Task<long> AddAsync(T entity, CancellationToken ct = default);

    public virtual Task<bool> DeleteAsync(long id, CancellationToken ct = default)
    {
        var sql = _softDelete
            ? $"UPDATE {TableName} SET IsDeleted = 1, UpdatedAt = SYSUTCDATETIME() WHERE Id = @Id AND IsDeleted = 0"
            : $"DELETE FROM {TableName} WHERE Id = @Id";

        return TranslateAsync(async () => await Connection.ExecuteAsync(Command(sql, new { Id = id }, ct)) > 0);
    }
}
