using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;
using StayHub.Bookings.Bll.Events;
using StayHub.Bookings.Dal.Repositories;
using StayHub.Messaging;

namespace StayHub.Bookings.Tests;

/// <summary>
/// Лаб. 08: обробка подій Каталогу проти справжньої БД (STAYHUB_TEST_DB, як DatabaseIntegrationTests):
/// оновлення копії dbo.Rooms, незмінність знімків BookingRooms, ідемпотентність, out-of-order.
/// </summary>
public class CatalogSyncTests
{
    private static readonly string? ConnectionString = Environment.GetEnvironmentVariable("STAYHUB_TEST_DB");

    private static async Task<(string Name, decimal Price, decimal SnapshotPrice)> ReadAsync(long roomId)
    {
        await using var c = new SqlConnection(ConnectionString);
        var room = await c.QuerySingleAsync<(string, decimal)>("SELECT RoomTypeName, PricePerNight FROM dbo.Rooms WHERE Id = @roomId", new { roomId });
        var snapshot = await c.QueryFirstOrDefaultAsync<decimal?>("SELECT TOP 1 PricePerNight FROM dbo.BookingRooms WHERE RoomId = @roomId", new { roomId });
        return (room.Item1, room.Item2, snapshot ?? -1);
    }

    [SkippableFact]
    public async Task Price_event_updates_room_copies_once_and_keeps_booking_snapshots()
    {
        Skip.If(ConnectionString is null, "STAYHUB_TEST_DB is not set");
        var before = await ReadAsync(101);
        var handler = new RoomTypePriceChangedHandler(new CatalogSyncRepository(ConnectionString!), NullLogger<RoomTypePriceChangedHandler>.Instance);
        var e = new RoomTypePriceChangedEvent(1, "Готель", 1, before.Name, before.Price, before.Price + 7) { OccurredAt = DateTime.UtcNow };

        await handler.HandleAsync(e, default);
        await handler.HandleAsync(e, default);                                // повторна доставка

        var after = await ReadAsync(101);
        Assert.Equal(before.Price + 7, after.Price);
        Assert.Equal(before.SnapshotPrice, after.SnapshotPrice);              // знімок у бронюванні не змінився
        await using var c = new SqlConnection(ConnectionString);
        Assert.Equal(1, await c.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.ProcessedEvents WHERE EventId = @id", new { id = e.EventId }));

        // подія, що прийшла не по порядку (старіша), новішу ціну не перезаписує
        var stale = e with { EventId = Guid.NewGuid(), NewPrice = 1, OccurredAt = e.OccurredAt.AddMinutes(-5) };
        await handler.HandleAsync(stale, default);
        Assert.Equal(before.Price + 7, (await ReadAsync(101)).Price);
    }
}
