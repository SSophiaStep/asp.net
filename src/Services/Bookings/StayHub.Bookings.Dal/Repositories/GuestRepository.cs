using System.Data;
using Microsoft.Data.SqlClient;
using StayHub.Bookings.Dal.Abstractions;
using StayHub.Bookings.Dal.Infrastructure;
using StayHub.Bookings.Domain.Exceptions;
using StayHub.Bookings.Domain.Models;

namespace StayHub.Bookings.Dal.Repositories;

/// <summary>
/// Репозиторій гостей на ЧИСТОМУ ADO.NET (Microsoft.Data.SqlClient):
/// SqlCommand + типізовані SqlParameter + ручне читання SqlDataReader.
/// Свідомо НЕ успадковує Generic Repository.
/// </summary>
public sealed class GuestRepository : RepositoryBase, IGuestRepository
{
    private const string Columns =
        "Id, Email, FullName, Phone, Country, CreatedAt, UpdatedAt, IsDeleted, RowVersion";

    private const string InsertedColumns =
        "INSERTED.Id, INSERTED.Email, INSERTED.FullName, INSERTED.Phone, INSERTED.Country, " +
        "INSERTED.CreatedAt, INSERTED.UpdatedAt, INSERTED.IsDeleted, INSERTED.RowVersion";

    public GuestRepository(SqlConnection connection, Func<SqlTransaction?> currentTransaction)
        : base(connection, currentTransaction) { }

    public Task<Guest?> GetByIdAsync(long id, CancellationToken ct = default) => TranslateAsync(async () =>
    {
        const string sql = $"SELECT {Columns} FROM dbo.Guests WHERE Id = @Id AND IsDeleted = 0";

        await EnsureOpenAsync(ct);
        await using var command = CreateCommand(sql);
        command.Parameters.Add("@Id", SqlDbType.BigInt).Value = id;           // лише параметр

        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? Map(reader) : null;
    });

    public Task<Guest?> GetByEmailAsync(string email, CancellationToken ct = default) => TranslateAsync(async () =>
    {
        const string sql = $"SELECT {Columns} FROM dbo.Guests WHERE Email = @Email";

        await EnsureOpenAsync(ct);
        await using var command = CreateCommand(sql);
        command.Parameters.Add("@Email", SqlDbType.NVarChar, 256).Value = NormalizeEmail(email);

        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? Map(reader) : null;
    });

    public Task<PagedResult<Guest>> SearchAsync(string? term, int page, int pageSize, CancellationToken ct = default)
        => TranslateAsync(async () =>
        {
            // COUNT(*) OVER() — загальна кількість рядків разом зі сторінкою, одним запитом.
            const string sql = $"""
                SELECT {Columns}, COUNT(*) OVER() AS TotalCount
                FROM dbo.Guests
                WHERE IsDeleted = 0
                  AND (@Term IS NULL OR FullName LIKE @Term ESCAPE '\' OR Email LIKE @Term ESCAPE '\')
                ORDER BY FullName, Id
                OFFSET @Skip ROWS FETCH NEXT @Take ROWS ONLY
                """;

            await EnsureOpenAsync(ct);
            await using var command = CreateCommand(sql);
            command.Parameters.Add("@Term", SqlDbType.NVarChar, 210).Value =
                string.IsNullOrWhiteSpace(term) ? DBNull.Value : $"%{EscapeLike(term.Trim())}%";
            command.Parameters.Add("@Skip", SqlDbType.Int).Value = (page - 1) * pageSize;
            command.Parameters.Add("@Take", SqlDbType.Int).Value = pageSize;

            var items = new List<Guest>();
            var total = 0;
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                items.Add(Map(reader));
                total = reader.GetInt32(reader.GetOrdinal("TotalCount"));
            }

            if (items.Count == 0 && page > 1)
                total = await CountAsync(term, ct);

            return new PagedResult<Guest>(items, page, pageSize, total);
        });

    public Task<Guest> CreateAsync(Guest guest, CancellationToken ct = default) => TranslateAsync(async () =>
    {
        const string sql = $"""
            INSERT INTO dbo.Guests (Email, FullName, Phone, Country, CreatedBy)
            OUTPUT {InsertedColumns}
            VALUES (@Email, @FullName, @Phone, @Country, @User)
            """;

        await EnsureOpenAsync(ct);
        await using var command = CreateCommand(sql);
        AddGuestParameters(command, guest);
        command.Parameters.Add("@User", SqlDbType.NVarChar, 100).Value = "api";

        await using var reader = await command.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        return Map(reader);
    });

    public Task<Guest> UpdateAsync(Guest guest, byte[]? expectedRowVersion, CancellationToken ct = default)
        => TranslateAsync(async () =>
        {
            const string sql = $"""
                UPDATE dbo.Guests
                SET Email = @Email, FullName = @FullName, Phone = @Phone, Country = @Country,
                    UpdatedAt = SYSUTCDATETIME(), UpdatedBy = @User
                OUTPUT {InsertedColumns}
                WHERE Id = @Id AND IsDeleted = 0
                  AND (@RowVersion IS NULL OR RowVersion = @RowVersion)
                """;

            await EnsureOpenAsync(ct);
            Guest? updated = null;
            await using (var command = CreateCommand(sql))
            {
                AddGuestParameters(command, guest);
                command.Parameters.Add("@Id", SqlDbType.BigInt).Value = guest.Id;
                command.Parameters.Add("@User", SqlDbType.NVarChar, 100).Value = "api";
                command.Parameters.Add("@RowVersion", SqlDbType.Binary, 8).Value =
                    expectedRowVersion is null ? DBNull.Value : expectedRowVersion;

                await using var reader = await command.ExecuteReaderAsync(ct);
                if (await reader.ReadAsync(ct)) updated = Map(reader);
            }

            if (updated is not null) return updated;

            // 0 рядків: або запису немає, або його вже змінив хтось інший
            if (await GetByIdAsync(guest.Id, ct) is null)
                throw new NotFoundException($"Guest {guest.Id} not found");
            throw new ConcurrencyException($"Guest {guest.Id} was modified by another user. Reload and retry.");
        });

    public Task<bool> SoftDeleteAsync(long id, CancellationToken ct = default) => TranslateAsync(async () =>
    {
        const string sql = """
            UPDATE dbo.Guests SET IsDeleted = 1, UpdatedAt = SYSUTCDATETIME(), UpdatedBy = @User
            WHERE Id = @Id AND IsDeleted = 0
            """;

        await EnsureOpenAsync(ct);
        await using var command = CreateCommand(sql);
        command.Parameters.Add("@Id", SqlDbType.BigInt).Value = id;
        command.Parameters.Add("@User", SqlDbType.NVarChar, 100).Value = "api";
        return await command.ExecuteNonQueryAsync(ct) > 0;
    });

    // ------------------------------------------------------------------ helpers

    private SqlCommand CreateCommand(string sql)
        => new(sql, Connection, Transaction) { CommandTimeout = CommandTimeoutSeconds };

    private async Task<int> CountAsync(string? term, CancellationToken ct)
    {
        const string sql = """
            SELECT COUNT(*) FROM dbo.Guests
            WHERE IsDeleted = 0
              AND (@Term IS NULL OR FullName LIKE @Term ESCAPE '\' OR Email LIKE @Term ESCAPE '\')
            """;
        await using var command = CreateCommand(sql);
        command.Parameters.Add("@Term", SqlDbType.NVarChar, 210).Value =
            string.IsNullOrWhiteSpace(term) ? DBNull.Value : $"%{EscapeLike(term.Trim())}%";
        return (int)(await command.ExecuteScalarAsync(ct) ?? 0);
    }

    private static void AddGuestParameters(SqlCommand command, Guest guest)
    {
        command.Parameters.Add("@Email", SqlDbType.NVarChar, 256).Value = NormalizeEmail(guest.Email);
        command.Parameters.Add("@FullName", SqlDbType.NVarChar, 200).Value = guest.FullName.Trim();
        command.Parameters.Add("@Phone", SqlDbType.NVarChar, 30).Value = (object?)guest.Phone ?? DBNull.Value;
        command.Parameters.Add("@Country", SqlDbType.Char, 2).Value = guest.Country.ToUpperInvariant();
    }

    private static Guest Map(SqlDataReader r) => new()
    {
        Id = r.GetInt64(r.GetOrdinal("Id")),
        Email = r.GetString(r.GetOrdinal("Email")),
        FullName = r.GetString(r.GetOrdinal("FullName")),
        Phone = r.IsDBNull(r.GetOrdinal("Phone")) ? null : r.GetString(r.GetOrdinal("Phone")),
        Country = r.GetString(r.GetOrdinal("Country")),
        CreatedAt = r.GetDateTime(r.GetOrdinal("CreatedAt")),
        UpdatedAt = r.IsDBNull(r.GetOrdinal("UpdatedAt")) ? null : r.GetDateTime(r.GetOrdinal("UpdatedAt")),
        IsDeleted = r.GetBoolean(r.GetOrdinal("IsDeleted")),
        RowVersion = (byte[])r["RowVersion"]
    };

    private static string NormalizeEmail(string email) => email.Trim().ToLowerInvariant();

    /// <summary>Екранування спецсимволів LIKE (%, _, [) — щоб пошук «50%» шукав саме «50%».</summary>
    private static string EscapeLike(string value) => value
        .Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_").Replace("[", @"\[");
}
