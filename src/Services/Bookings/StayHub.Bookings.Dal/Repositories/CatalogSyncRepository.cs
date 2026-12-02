using Dapper;
using Microsoft.Data.SqlClient;

namespace StayHub.Bookings.Dal.Repositories;

/// <summary>Результат застосування події до локальної копії довідника Rooms.</summary>
public sealed record SyncResult(bool Duplicate, int RowsUpdated);

/// <summary>
/// Лаб. 08: оновлення локальної копії довідника номерів (dbo.Rooms) подіями з Каталогу — за політикою
/// дублювання з Лаб. 01. Знімки в оформлених бронюваннях (dbo.BookingRooms) НЕ змінюються.
/// Ідемпотентність: INSERT у dbo.ProcessedEvents і UPDATE dbo.Rooms — в одній транзакції;
/// порушення PRIMARY KEY (2627) = подію вже оброблено → транзакція відкочується, нічого не змінюється.
/// Out-of-order: рядок оновлюється, лише якщо його SyncedAt старший за час події.
/// </summary>
public sealed class CatalogSyncRepository(string connectionString)
{
    private const int PrimaryKeyViolation = 2627;

    public Task<SyncResult> ApplyRoomTypePriceAsync(Guid eventId, string eventType, DateTime occurredAt,
        long hotelId, string roomTypeName, decimal newPrice, CancellationToken ct)
        => ApplyAsync(eventId, eventType, occurredAt, """
            UPDATE dbo.Rooms
               SET PricePerNight = @NewPrice, SyncedAt = @OccurredAt
             WHERE HotelId = @HotelId AND RoomTypeName = @RoomTypeName AND SyncedAt < @OccurredAt;
            """, new { NewPrice = newPrice, OccurredAt = occurredAt, HotelId = hotelId, RoomTypeName = roomTypeName }, ct);

    public Task<SyncResult> ApplyHotelRenamedAsync(Guid eventId, string eventType, DateTime occurredAt,
        long hotelId, string newName, CancellationToken ct)
        => ApplyAsync(eventId, eventType, occurredAt, """
            UPDATE dbo.Rooms
               SET HotelName = @NewName, SyncedAt = @OccurredAt
             WHERE HotelId = @HotelId AND SyncedAt < @OccurredAt;
            """, new { NewName = newName, OccurredAt = occurredAt, HotelId = hotelId }, ct);

    public async Task<bool> IsProcessedAsync(Guid eventId, CancellationToken ct)
    {
        await using var connection = new SqlConnection(connectionString);
        return await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(1) FROM dbo.ProcessedEvents WHERE EventId = @eventId", new { eventId }, cancellationToken: ct)) > 0;
    }

    private async Task<SyncResult> ApplyAsync(Guid eventId, string eventType, DateTime occurredAt, string update, object args,
        CancellationToken ct)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var tx = (SqlTransaction)await connection.BeginTransactionAsync(ct);
        try
        {
            await connection.ExecuteAsync(new CommandDefinition(
                "INSERT INTO dbo.ProcessedEvents (EventId, EventType, OccurredAt) VALUES (@eventId, @eventType, @occurredAt);",
                new { eventId, eventType, occurredAt }, tx, cancellationToken: ct));

            var rows = await connection.ExecuteAsync(new CommandDefinition(update, args, tx, cancellationToken: ct));
            await tx.CommitAsync(ct);
            return new SyncResult(false, rows);
        }
        catch (SqlException ex) when (ex.Number == PrimaryKeyViolation)
        {
            await tx.RollbackAsync(ct);
            return new SyncResult(true, 0);
        }
        catch
        {
            await tx.RollbackAsync(CancellationToken.None);
            throw;
        }
    }
}
