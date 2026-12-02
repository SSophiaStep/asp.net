using Microsoft.Extensions.Logging;
using StayHub.Bookings.Dal.Repositories;
using StayHub.Messaging;

namespace StayHub.Bookings.Bll.Events;

/// <summary>
/// Лаб. 08: Каталог змінив ціну типу номера → оновити PricePerNight у локальній копії dbo.Rooms.
/// Ціни в оформлених бронюваннях (BookingRooms.PricePerNight) — знімок на момент бронювання, не змінюються.
/// </summary>
public sealed class RoomTypePriceChangedHandler(CatalogSyncRepository sync, ILogger<RoomTypePriceChangedHandler> logger)
    : IIntegrationEventHandler<RoomTypePriceChangedEvent>
{
    public async Task HandleAsync(RoomTypePriceChangedEvent e, CancellationToken ct)
    {
        var result = await sync.ApplyRoomTypePriceAsync(e.EventId, nameof(RoomTypePriceChangedEvent), e.OccurredAt,
            e.HotelId, e.RoomTypeName, e.NewPrice, ct);

        if (result.Duplicate)
            logger.LogInformation("Duplicate event {EventId} skipped ({EventType}, hotel {HotelId}, room type {RoomTypeName})",
                e.EventId, nameof(RoomTypePriceChangedEvent), e.HotelId, e.RoomTypeName);
        else
            logger.LogInformation("Room copies of hotel {HotelId} / {RoomTypeName}: price {OldPrice} -> {NewPrice}, {Rows} row(s) updated (event {EventId})",
                e.HotelId, e.RoomTypeName, e.OldPrice, e.NewPrice, result.RowsUpdated, e.EventId);
    }
}

/// <summary>Лаб. 08: Каталог перейменував готель → оновити HotelName у локальній копії dbo.Rooms.</summary>
public sealed class HotelRenamedHandler(CatalogSyncRepository sync, ILogger<HotelRenamedHandler> logger)
    : IIntegrationEventHandler<HotelRenamedEvent>
{
    public async Task HandleAsync(HotelRenamedEvent e, CancellationToken ct)
    {
        var result = await sync.ApplyHotelRenamedAsync(e.EventId, nameof(HotelRenamedEvent), e.OccurredAt, e.HotelId, e.NewName, ct);

        if (result.Duplicate)
            logger.LogInformation("Duplicate event {EventId} skipped ({EventType}, hotel {HotelId})", e.EventId, nameof(HotelRenamedEvent), e.HotelId);
        else
            logger.LogInformation("Room copies of hotel {HotelId}: renamed '{OldName}' -> '{NewName}', {Rows} row(s) updated (event {EventId})",
                e.HotelId, e.OldName, e.NewName, result.RowsUpdated, e.EventId);
    }
}
