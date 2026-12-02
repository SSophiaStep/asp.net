using Microsoft.Extensions.Logging;
using StayHub.Catalog.Bll.Abstractions;
using StayHub.Catalog.Bll.Caching;
using StayHub.Catalog.Bll.Dtos;
using StayHub.Messaging;

namespace StayHub.Catalog.Bll.Events;

// ---------------------------------------------------------------------------------------------
// Лаб. 08: Каталог — власник даних — публікує інтеграційні події після УСПІШНОГО збереження змін.
// Ланцюг декораторів: метрики (Лаб. 07) → публікація подій → кеш (Лаб. 06) → BLL (Лаб. 03, SaveChanges).
// Якщо SaveChanges кинув виняток — до публікації справа не доходить. Якщо після збереження недоступний
// брокер — зміна лишається в БД, подія логується як втрачена (гарантію дав би Transactional Outbox).
// ---------------------------------------------------------------------------------------------

public sealed class PublishingHotelService(CachedHotelService inner, IEventPublisher publisher, ILogger<PublishingHotelService> logger)
    : IHotelService
{
    public Task<PagedResult<HotelDto>> GetListAsync(HotelQuery query, CancellationToken ct = default) => inner.GetListAsync(query, ct);
    public Task<HotelDetailsDto> GetByIdAsync(int id, CancellationToken ct = default) => inner.GetByIdAsync(id, ct);
    public Task<HotelDetailsDto> CreateAsync(CreateHotelDto input, CancellationToken ct = default) => inner.CreateAsync(input, ct);
    public Task PublishAsync(int id, bool publish, CancellationToken ct = default) => inner.PublishAsync(id, publish, ct);
    public Task DeleteAsync(int id, CancellationToken ct = default) => inner.DeleteAsync(id, ct);

    public async Task<HotelDetailsDto> UpdateAsync(int id, UpdateHotelDto input, CancellationToken ct = default)
    {
        var oldName = (await inner.GetByIdAsync(id, ct)).Name;
        var updated = await inner.UpdateAsync(id, input, ct);                         // 1) зміни збережено

        if (!string.Equals(oldName, updated.Name, StringComparison.Ordinal))         // 2) лише тоді — подія
            await SafePublishAsync(new HotelRenamedEvent(id, oldName, updated.Name), RoutingKeys.HotelRenamed, ct);
        return updated;
    }

    private Task SafePublishAsync(IntegrationEvent e, string routingKey, CancellationToken ct)
        => EventPublishing.SafePublishAsync(publisher, logger, e, routingKey, ct);
}

public sealed class PublishingRoomTypeService(CachedRoomTypeService inner, IEventPublisher publisher, ILogger<PublishingRoomTypeService> logger)
    : IRoomTypeService
{
    public Task<PagedResult<RoomTypeDto>> GetListAsync(RoomTypeQuery query, CancellationToken ct = default) => inner.GetListAsync(query, ct);
    public Task<RoomTypeDto> GetByIdAsync(int id, CancellationToken ct = default) => inner.GetByIdAsync(id, ct);
    public Task<RoomTypeDto> CreateAsync(int hotelId, CreateRoomTypeDto input, CancellationToken ct = default) => inner.CreateAsync(hotelId, input, ct);
    public Task<RoomTypeDto> AddAmenityAsync(int id, AddAmenityDto input, CancellationToken ct = default) => inner.AddAmenityAsync(id, input, ct);
    public Task RemoveAmenityAsync(int id, int amenityId, CancellationToken ct = default) => inner.RemoveAmenityAsync(id, amenityId, ct);
    public Task<RoomDto> AddRoomAsync(int id, CreateRoomDto input, CancellationToken ct = default) => inner.AddRoomAsync(id, input, ct);
    public Task SetRoomActiveAsync(int id, int roomId, bool active, CancellationToken ct = default) => inner.SetRoomActiveAsync(id, roomId, active, ct);

    public async Task<RoomTypeDto> ChangePriceAsync(int id, ChangePriceDto input, CancellationToken ct = default)
    {
        var oldPrice = (await inner.GetByIdAsync(id, ct)).BasePrice;
        var updated = await inner.ChangePriceAsync(id, input, ct);                    // 1) зміни збережено

        if (updated.BasePrice != oldPrice)                                           // 2) лише тоді — подія
            await EventPublishing.SafePublishAsync(publisher, logger,
                new RoomTypePriceChangedEvent(updated.HotelId, updated.HotelName, updated.Id, updated.Name, oldPrice, updated.BasePrice),
                RoutingKeys.RoomTypePriceChanged, ct);
        return updated;
    }
}

internal static class EventPublishing
{
    public static async Task SafePublishAsync(IEventPublisher publisher, ILogger logger, IntegrationEvent e, string routingKey, CancellationToken ct)
    {
        try
        {
            await publisher.PublishAsync(e, routingKey, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // зміна в БД уже збережена — запит не провалюємо, але втрата події має бути помітною
            logger.LogError(ex, "Failed to publish {EventType} {EventId} ({RoutingKey}) after the change was saved — copies in other services stay stale until the next change",
                e.GetType().Name, e.EventId, routingKey);
        }
    }
}
