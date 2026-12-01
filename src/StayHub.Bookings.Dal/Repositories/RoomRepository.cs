using Dapper;
using Microsoft.Data.SqlClient;
using StayHub.Bookings.Dal.Abstractions;
using StayHub.Bookings.Dal.Infrastructure;
using StayHub.Bookings.Domain.Models;

namespace StayHub.Bookings.Dal.Repositories;

/// <summary>
/// Локальна копія довідника номерів з Каталогу (ADO.NET + Dapper).
/// CRUD успадковано з BaseDapperRepository; тут — лише специфічні запити.
/// </summary>
public sealed class RoomRepository : BaseDapperRepository<Room>, IRoomRepository
{
    public RoomRepository(SqlConnection connection, Func<SqlTransaction?> currentTransaction)
        : base(connection, currentTransaction, "dbo.Rooms") { }

    public override Task<IReadOnlyList<Room>> GetAllAsync(CancellationToken ct = default)
        => TranslateAsync(async () => (IReadOnlyList<Room>)(await Connection.QueryAsync<Room>(Command(
            "SELECT * FROM dbo.Rooms WHERE IsActive = 1 ORDER BY HotelName, RoomNumber", null, ct))).AsList());

    public Task<IReadOnlyList<Room>> GetByIdsAsync(IEnumerable<long> ids, CancellationToken ct = default)
        => TranslateAsync(async () =>
        {
            var list = ids.Distinct().ToArray();
            if (list.Length == 0) return (IReadOnlyList<Room>)Array.Empty<Room>();

            // Dapper розгортає @Ids у (@Ids1, @Ids2, ...) — значення все одно передаються параметрами
            return (IReadOnlyList<Room>)(await Connection.QueryAsync<Room>(Command(
                "SELECT * FROM dbo.Rooms WHERE Id IN @Ids", new { Ids = list }, ct))).AsList();
        });

    public Task<IReadOnlyList<Room>> GetAvailableAsync(DateTime checkIn, DateTime checkOut, int minCapacity,
        long? hotelId, CancellationToken ct = default)
        => TranslateAsync(async () =>
        {
            const string sql = """
                SELECT r.*
                FROM dbo.Rooms AS r
                WHERE r.IsActive = 1
                  AND r.Capacity >= @MinCapacity
                  AND (@HotelId IS NULL OR r.HotelId = @HotelId)
                  AND NOT EXISTS (
                        SELECT 1
                        FROM dbo.BookingRooms AS br
                        JOIN dbo.Bookings     AS b ON b.Id = br.BookingId
                        WHERE br.RoomId = r.Id
                          AND b.IsDeleted = 0
                          AND b.Status NOT IN ('Cancelled', 'CheckedOut')
                          AND b.CheckInDate  < @CheckOut
                          AND b.CheckOutDate > @CheckIn)
                ORDER BY r.PricePerNight, r.HotelName, r.RoomNumber
                """;

            return (IReadOnlyList<Room>)(await Connection.QueryAsync<Room>(Command(sql, new
            {
                CheckIn = checkIn.Date,
                CheckOut = checkOut.Date,
                MinCapacity = minCapacity,
                HotelId = hotelId
            }, ct))).AsList();
        });

    public Task UpsertAsync(Room room, CancellationToken ct = default)
        => TranslateAsync(() => Connection.ExecuteAsync(Command("""
            MERGE dbo.Rooms WITH (HOLDLOCK) AS t
            USING (SELECT @Id AS Id) AS s ON t.Id = s.Id
            WHEN MATCHED THEN
                UPDATE SET HotelId = @HotelId, HotelName = @HotelName, RoomNumber = @RoomNumber,
                           RoomTypeName = @RoomTypeName, Capacity = @Capacity, PricePerNight = @PricePerNight,
                           IsActive = @IsActive, SyncedAt = SYSUTCDATETIME()
            WHEN NOT MATCHED THEN
                INSERT (Id, HotelId, HotelName, RoomNumber, RoomTypeName, Capacity, PricePerNight, IsActive)
                VALUES (@Id, @HotelId, @HotelName, @RoomNumber, @RoomTypeName, @Capacity, @PricePerNight, @IsActive);
            """, new
        {
            room.Id, room.HotelId, room.HotelName, room.RoomNumber, room.RoomTypeName,
            room.Capacity, room.PricePerNight, room.IsActive
        }, ct)));

    /// <summary>Id номера задає Каталог (не IDENTITY), тому додавання = upsert копії.</summary>
    public override async Task<long> AddAsync(Room entity, CancellationToken ct = default)
    {
        await UpsertAsync(entity, ct);
        return entity.Id;
    }

    /// <summary>Номери з історією бронювань фізично не видаляються — лише деактивуються.</summary>
    public override Task<bool> DeleteAsync(long id, CancellationToken ct = default)
        => TranslateAsync(async () => await Connection.ExecuteAsync(Command(
            "UPDATE dbo.Rooms SET IsActive = 0, SyncedAt = SYSUTCDATETIME() WHERE Id = @Id AND IsActive = 1",
            new { Id = id }, ct)) > 0);
}
