using System.Diagnostics;
using System.Diagnostics.Metrics;
using StayHub.Catalog.Bll.Abstractions;
using StayHub.Catalog.Bll.Caching;
using StayHub.Catalog.Bll.Dtos;

namespace StayHub.Catalog.Bll.Metrics;

/// <summary>
/// Лаб. 07: бізнес-метрики каталогу (Meter "StayHub.Catalog.Api", Singleton через IMeterFactory).
/// hotels.changed (тег change: created | updated | published | unpublished | deleted), room_types.price_changed
/// (тег direction: up | down), catalog.operation.duration (усі виконання, тег status), gauge in-flight.
/// Метрики кешу — окремий Meter "StayHub.Catalog.Cache" (Лаб. 06).
/// </summary>
public sealed class CatalogMetrics
{
    public const string MeterName = "StayHub.Catalog.Api";

    private readonly Counter<long> _hotelsChanged;
    private readonly Counter<long> _priceChanged;
    private readonly Histogram<double> _duration;
    private long _inFlight;

    public CatalogMetrics(IMeterFactory meterFactory)
    {
        var meter = meterFactory.Create(MeterName);
        _hotelsChanged = meter.CreateCounter<long>("hotels.changed", "{hotel}", "Hotel changes by kind");
        _priceChanged = meter.CreateCounter<long>("room_types.price_changed", "{room_type}", "Room type price changes");
        _duration = meter.CreateHistogram<double>("catalog.operation.duration", "ms", "Duration of catalog operations (incl. cache)");
        meter.CreateObservableGauge("catalog.operations.in_flight", () => Interlocked.Read(ref _inFlight),
            "{operation}", "Catalog operations in progress");
    }

    public void HotelChanged(string change) => _hotelsChanged.Add(1, new TagList { { "change", change } });

    public void PriceChanged(bool increased) => _priceChanged.Add(1, new TagList { { "direction", increased ? "up" : "down" } });

    public async Task<T> MeasureAsync<T>(string operation, Func<Task<T>> action)
    {
        Interlocked.Increment(ref _inFlight);
        var started = Stopwatch.GetTimestamp();
        var status = "failure";
        try
        {
            var result = await action();
            status = "success";
            return result;
        }
        finally
        {
            _duration.Record(Stopwatch.GetElapsedTime(started).TotalMilliseconds,
                new TagList { { "operation", operation }, { "status", status } });
            Interlocked.Decrement(ref _inFlight);
        }
    }

    public Task MeasureAsync(string operation, Func<Task> action)
        => MeasureAsync(operation, async () => { await action(); return true; });
}

/// <summary>Метрики поверх кешованого сервісу готелів (тривалість читання вже враховує кеш).</summary>
public sealed class MeteredHotelService(Events.PublishingHotelService inner, CatalogMetrics metrics) : IHotelService
{
    public Task<PagedResult<HotelDto>> GetListAsync(HotelQuery query, CancellationToken ct = default)
        => metrics.MeasureAsync("list_hotels", () => inner.GetListAsync(query, ct));

    public Task<HotelDetailsDto> GetByIdAsync(int id, CancellationToken ct = default)
        => metrics.MeasureAsync("get_hotel", () => inner.GetByIdAsync(id, ct));

    public async Task<HotelDetailsDto> CreateAsync(CreateHotelDto input, CancellationToken ct = default)
    {
        var hotel = await metrics.MeasureAsync("create_hotel", () => inner.CreateAsync(input, ct));
        metrics.HotelChanged("created");
        return hotel;
    }

    public async Task<HotelDetailsDto> UpdateAsync(int id, UpdateHotelDto input, CancellationToken ct = default)
    {
        var hotel = await metrics.MeasureAsync("update_hotel", () => inner.UpdateAsync(id, input, ct));
        metrics.HotelChanged("updated");
        return hotel;
    }

    public async Task PublishAsync(int id, bool publish, CancellationToken ct = default)
    {
        await metrics.MeasureAsync(publish ? "publish_hotel" : "unpublish_hotel", () => inner.PublishAsync(id, publish, ct));
        metrics.HotelChanged(publish ? "published" : "unpublished");
    }

    public async Task DeleteAsync(int id, CancellationToken ct = default)
    {
        await metrics.MeasureAsync("delete_hotel", () => inner.DeleteAsync(id, ct));
        metrics.HotelChanged("deleted");
    }
}

/// <summary>Метрики поверх кешованого сервісу типів номерів.</summary>
public sealed class MeteredRoomTypeService(Events.PublishingRoomTypeService inner, CatalogMetrics metrics) : IRoomTypeService
{
    public Task<PagedResult<RoomTypeDto>> GetListAsync(RoomTypeQuery query, CancellationToken ct = default) => inner.GetListAsync(query, ct);

    public Task<RoomTypeDto> GetByIdAsync(int id, CancellationToken ct = default)
        => metrics.MeasureAsync("get_room_type", () => inner.GetByIdAsync(id, ct));

    public Task<RoomTypeDto> CreateAsync(int hotelId, CreateRoomTypeDto input, CancellationToken ct = default)
        => metrics.MeasureAsync("create_room_type", () => inner.CreateAsync(hotelId, input, ct));

    public async Task<RoomTypeDto> ChangePriceAsync(int id, ChangePriceDto input, CancellationToken ct = default)
    {
        var before = (await inner.GetByIdAsync(id, ct)).BasePrice;
        var updated = await metrics.MeasureAsync("change_price", () => inner.ChangePriceAsync(id, input, ct));
        metrics.PriceChanged(updated.BasePrice > before);
        return updated;
    }

    public Task<RoomTypeDto> AddAmenityAsync(int id, AddAmenityDto input, CancellationToken ct = default)
        => metrics.MeasureAsync("add_amenity", () => inner.AddAmenityAsync(id, input, ct));

    public Task RemoveAmenityAsync(int id, int amenityId, CancellationToken ct = default)
        => metrics.MeasureAsync("remove_amenity", () => inner.RemoveAmenityAsync(id, amenityId, ct));

    public Task<RoomDto> AddRoomAsync(int id, CreateRoomDto input, CancellationToken ct = default)
        => metrics.MeasureAsync("add_room", () => inner.AddRoomAsync(id, input, ct));

    public Task SetRoomActiveAsync(int id, int roomId, bool active, CancellationToken ct = default)
        => metrics.MeasureAsync("set_room_active", () => inner.SetRoomActiveAsync(id, roomId, active, ct));
}
