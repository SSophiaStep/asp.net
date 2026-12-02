using System.Data;
using Dapper;
using Microsoft.Data.SqlClient;
using StayHub.Bookings.Dal.Abstractions;
using StayHub.Bookings.Dal.Infrastructure;
using StayHub.Bookings.Domain.Models;

namespace StayHub.Bookings.Dal.Repositories;

/// <summary>
/// Агрегат «Бронювання» (ADO.NET + Dapper): multi-mapping, пагінація, виклики процедур з Лаб. 01.
/// </summary>
public sealed class BookingRepository : BaseDapperRepository<Booking>, IBookingRepository
{
    private const string BookingColumns = """
        b.Id, b.BookingNumber, b.GuestId, b.CheckInDate, b.CheckOutDate, b.Status, b.TotalAmount,
        b.Currency, b.CreatedAt, b.UpdatedAt, b.IsDeleted, b.RowVersion
        """;

    public BookingRepository(SqlConnection connection, Func<SqlTransaction?> currentTransaction)
        : base(connection, currentTransaction, "dbo.Bookings", softDelete: true) { }

    /// <summary>
    /// Бронювання + BookingDetails (1:1) + BookingRooms (M:N) ОДНИМ запитом.
    /// Кожен рядок JOIN = Booking + Details + один номер; splitOn вказує, де починається наступний об'єкт.
    /// </summary>
    public Task<Booking?> GetWithDetailsAsync(long id, CancellationToken ct = default) => TranslateAsync(async () =>
    {
        const string sql = $"""
            SELECT {BookingColumns},
                   d.BookingId, d.AdultsCount, d.ChildrenCount, d.EstimatedArrivalTime, d.ContactPhone, d.SpecialRequests,
                   br.RoomId, br.HotelName, br.RoomNumber, br.RoomTypeName, br.PricePerNight, br.Nights, br.Discount, br.LineTotal
            FROM dbo.Bookings AS b
            LEFT JOIN dbo.BookingDetails AS d  ON d.BookingId  = b.Id
            LEFT JOIN dbo.BookingRooms   AS br ON br.BookingId = b.Id
            WHERE b.Id = @Id AND b.IsDeleted = 0
            ORDER BY br.HotelName, br.RoomNumber
            """;

        Booking? result = null;
        await Connection.QueryAsync<Booking, BookingDetails?, BookingRoom?, Booking>(
            Command(sql, new { Id = id }, ct),
            (booking, details, room) =>
            {
                result ??= booking;
                result.Details ??= details;
                if (room is not null)
                {
                    room.BookingId = result.Id;
                    result.Rooms.Add(room);
                }
                return result;
            },
            splitOn: "BookingId,RoomId");
        return result;
    });

    public Task<Booking?> GetForUpdateAsync(long id, CancellationToken ct = default)
        => TranslateAsync(() => Connection.QuerySingleOrDefaultAsync<Booking>(Command($"""
            SELECT {BookingColumns}
            FROM dbo.Bookings AS b WITH (UPDLOCK, ROWLOCK)
            WHERE b.Id = @Id AND b.IsDeleted = 0
            """, new { Id = id }, ct)));

    public Task<PagedResult<Booking>> GetPagedAsync(long? guestId, string? status, DateTime? checkInFrom,
        DateTime? checkInTo, int page, int pageSize, CancellationToken ct = default) => TranslateAsync(async () =>
    {
        // Фільтри — параметри з перевіркою на NULL (жодної конкатенації вхідних даних).
        // Під запит «бронювання гостя за статусом» є індекс IX_Bookings_GuestId_Status,
        // під «заїзди за період» — IX_Bookings_CheckInDate.
        const string sql = $"""
            SELECT {BookingColumns}, COUNT(*) OVER() AS TotalCount
            FROM dbo.Bookings AS b
            WHERE b.IsDeleted = 0
              AND (@GuestId     IS NULL OR b.GuestId = @GuestId)
              AND (@Status      IS NULL OR b.Status  = @Status)
              AND (@CheckInFrom IS NULL OR b.CheckInDate >= @CheckInFrom)
              AND (@CheckInTo   IS NULL OR b.CheckInDate <= @CheckInTo)
            ORDER BY b.CheckInDate DESC, b.Id DESC
            OFFSET @Skip ROWS FETCH NEXT @Take ROWS ONLY
            """;

        var rows = (await Connection.QueryAsync<BookingRow>(Command(sql, new
        {
            GuestId = guestId,
            Status = status,
            CheckInFrom = checkInFrom?.Date,
            CheckInTo = checkInTo?.Date,
            Skip = (page - 1) * pageSize,
            Take = pageSize
        }, ct))).AsList();

        var total = rows.Count > 0 ? rows[0].TotalCount : 0;
        return new PagedResult<Booking>(rows.Cast<Booking>().ToList(), page, pageSize, total);
    });

    public Task<IReadOnlyList<BookingStatusChange>> GetHistoryAsync(long bookingId, CancellationToken ct = default)
        => TranslateAsync(async () => (IReadOnlyList<BookingStatusChange>)(await Connection.QueryAsync<BookingStatusChange>(
            Command("""
                SELECT OldStatus, NewStatus, ChangedAt, ChangedBy, Reason
                FROM dbo.BookingStatusHistory
                WHERE BookingId = @BookingId
                ORDER BY ChangedAt, Id
                """, new { BookingId = bookingId }, ct))).AsList());

    /// <summary>
    /// Створення через usp_Booking_Create: перевірка доступності номерів + ЗНІМОК
    /// HotelName/RoomNumber/RoomTypeName/PricePerNight у BookingRooms (політика дублювання Лаб. 01).
    /// </summary>
    public override Task<long> AddAsync(Booking entity, CancellationToken ct = default) => TranslateAsync(async () =>
    {
        var p = new DynamicParameters();
        p.Add("@GuestId", entity.GuestId, DbType.Int64);
        p.Add("@CheckInDate", entity.CheckInDate.Date, DbType.Date);
        p.Add("@CheckOutDate", entity.CheckOutDate.Date, DbType.Date);
        p.Add("@RoomIds", System.Text.Json.JsonSerializer.Serialize(entity.Rooms.Select(r => r.RoomId)), DbType.String);
        p.Add("@AdultsCount", entity.Details?.AdultsCount ?? 1, DbType.Byte);
        p.Add("@ChildrenCount", entity.Details?.ChildrenCount ?? 0, DbType.Byte);
        p.Add("@SpecialRequests", entity.Details?.SpecialRequests, DbType.String, size: 1000);
        p.Add("@ContactPhone", entity.Details?.ContactPhone, DbType.String, size: 30);
        p.Add("@BookingNumber", string.IsNullOrWhiteSpace(entity.BookingNumber) ? null : entity.BookingNumber,
            DbType.String, size: 20);
        p.Add("@CreatedBy", "api", DbType.String, size: 100);
        p.Add("@BookingId", dbType: DbType.Int64, direction: ParameterDirection.Output);

        await Connection.ExecuteAsync(Command("dbo.usp_Booking_Create", p, ct, CommandType.StoredProcedure));
        return p.Get<long>("@BookingId");
    });

    public Task<byte[]> ChangeStatusAsync(long bookingId, string newStatus, string? changedBy, string? reason,
        byte[]? expectedRowVersion, CancellationToken ct = default) => TranslateAsync(async () =>
    {
        var p = new DynamicParameters();
        p.Add("@BookingId", bookingId, DbType.Int64);
        p.Add("@NewStatus", newStatus, DbType.String, size: 20);
        p.Add("@ChangedBy", changedBy, DbType.String, size: 100);
        p.Add("@Reason", reason, DbType.String, size: 500);
        p.Add("@ExpectedRowVersion", expectedRowVersion, DbType.Binary, size: 8);

        var row = await Connection.QuerySingleAsync<StatusRow>(
            Command("dbo.usp_Booking_ChangeStatus", p, ct, CommandType.StoredProcedure));
        return row.RowVersion;
    });

    public Task<bool> UpdateDetailsAsync(long bookingId, BookingDetails details, string? updatedBy, byte[]? expectedRowVersion,
        CancellationToken ct = default) => TranslateAsync(async () =>
    {
        // Один батч: спершу Bookings (перевірка RowVersion + аудит UpdatedBy з claims), потім 1:1 BookingDetails.
        const string sql = """
            UPDATE dbo.Bookings SET UpdatedAt = SYSUTCDATETIME(), UpdatedBy = @User
            WHERE Id = @Id AND IsDeleted = 0 AND (@RowVersion IS NULL OR RowVersion = @RowVersion);
            IF @@ROWCOUNT = 0 BEGIN SELECT CAST(0 AS BIT); RETURN; END;
            UPDATE dbo.BookingDetails
            SET AdultsCount = @Adults, ChildrenCount = @Children, EstimatedArrivalTime = @Arrival,
                ContactPhone = @Phone, SpecialRequests = @Requests
            WHERE BookingId = @Id;
            SELECT CAST(1 AS BIT);
            """;
        return await Connection.ExecuteScalarAsync<bool>(Command(sql, new
        {
            Id = bookingId, User = updatedBy, RowVersion = expectedRowVersion,
            Adults = details.AdultsCount, Children = details.ChildrenCount, Arrival = details.EstimatedArrivalTime,
            Phone = details.ContactPhone, Requests = details.SpecialRequests
        }, ct));
    });

    /// <summary>М'яке видалення через usp_Booking_SoftDelete (дозволено лише для Cancelled/CheckedOut).</summary>
    public override Task<bool> DeleteAsync(long id, CancellationToken ct = default) => TranslateAsync(async () =>
    {
        await Connection.ExecuteAsync(Command("dbo.usp_Booking_SoftDelete",
            new { BookingId = id, DeletedBy = "api" }, ct, CommandType.StoredProcedure));
        return true;
    });

    internal sealed class BookingRow : Booking
    {
        public int TotalCount { get; set; }
    }

    internal sealed class StatusRow
    {
        public long Id { get; set; }
        public string Status { get; set; } = "";
        public byte[] RowVersion { get; set; } = [];
    }
}
