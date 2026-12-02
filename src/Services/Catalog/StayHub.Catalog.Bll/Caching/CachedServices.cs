using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StayHub.Catalog.Bll.Abstractions;
using StayHub.Catalog.Bll.Dtos;
using StayHub.Catalog.Bll.Services;

namespace StayHub.Catalog.Bll.Caching;

// ---------------------------------------------------------------------------------------------
// Декоратори над сервісами Лаб. 03: кешування додається без змін бізнес-логіки.
// Читання — cache-aside через ITwoLevelCache; кожна операція запису ОДРАЗУ після успішного
// SaveChanges інвалідує пов'язані ключі (картку готелю, тип номера, усі сторінки списків).
// REST-контролери й gRPC-сервіс викликають ті самі інтерфейси → кеш спільний для обох протоколів.
// ---------------------------------------------------------------------------------------------

public sealed class CachedHotelService(HotelService inner, ITwoLevelCache cache) : IHotelService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<PagedResult<HotelDto>> GetListAsync(HotelQuery query, CancellationToken ct = default)
    {
        var version = await cache.GetVersionAsync(CacheKeys.HotelListVersion, ct);
        var key = CacheKeys.HotelList(version, Hash(query));
        return (await cache.GetOrCreateAsync(key, CacheProfiles.HotelList, c => inner.GetListAsync(query, c)!, ct))!;
    }

    public async Task<HotelDetailsDto> GetByIdAsync(int id, CancellationToken ct = default)
        => (await cache.GetOrCreateAsync(CacheKeys.Hotel(id), CacheProfiles.HotelDetails, c => inner.GetByIdAsync(id, c)!, ct))!;

    public async Task<HotelDetailsDto> CreateAsync(CreateHotelDto input, CancellationToken ct = default)
    {
        var created = await inner.CreateAsync(input, ct);
        await cache.BumpVersionAsync(CacheKeys.HotelListVersion, "HotelCreated", ct);
        return created;
    }

    public async Task<HotelDetailsDto> UpdateAsync(int id, UpdateHotelDto input, CancellationToken ct = default)
    {
        var updated = await inner.UpdateAsync(id, input, ct);
        await InvalidateHotelAsync(id, "HotelUpdated", ct);
        return updated;
    }

    public async Task PublishAsync(int id, bool publish, CancellationToken ct = default)
    {
        await inner.PublishAsync(id, publish, ct);
        await InvalidateHotelAsync(id, publish ? "HotelPublished" : "HotelUnpublished", ct);
    }

    public async Task DeleteAsync(int id, CancellationToken ct = default)
    {
        await inner.DeleteAsync(id, ct);
        await InvalidateHotelAsync(id, "HotelDeleted", ct);
    }

    private async Task InvalidateHotelAsync(int id, string reason, CancellationToken ct)
    {
        await cache.InvalidateAsync(reason, ct, CacheKeys.Hotel(id));                // картка
        await cache.BumpVersionAsync(CacheKeys.HotelListVersion, reason, ct);         // усі списки, де він міг бути
    }

    /// <summary>Ключ сторінки = хеш усіх параметрів запиту (сторінка, фільтри, сортування).</summary>
    private static string Hash(HotelQuery query)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(query, Json))))[..16].ToLowerInvariant();
}

public sealed class CachedRoomTypeService(RoomTypeService inner, ITwoLevelCache cache) : IRoomTypeService
{
    public Task<PagedResult<RoomTypeDto>> GetListAsync(RoomTypeQuery query, CancellationToken ct = default)
        => inner.GetListAsync(query, ct);                                            // список з фільтрами — без кешу

    public async Task<RoomTypeDto> GetByIdAsync(int id, CancellationToken ct = default)
        => (await cache.GetOrCreateAsync(CacheKeys.RoomType(id), CacheProfiles.RoomType, c => inner.GetByIdAsync(id, c)!, ct))!;

    public async Task<RoomTypeDto> CreateAsync(int hotelId, CreateRoomTypeDto input, CancellationToken ct = default)
    {
        var created = await inner.CreateAsync(hotelId, input, ct);
        await InvalidateAsync(created.Id, hotelId, "RoomTypeCreated", ct);
        return created;
    }

    public async Task<RoomTypeDto> ChangePriceAsync(int id, ChangePriceDto input, CancellationToken ct = default)
    {
        var updated = await inner.ChangePriceAsync(id, input, ct);
        await InvalidateAsync(id, updated.HotelId, "RoomTypePriceChanged", ct);
        return updated;
    }

    public async Task<RoomTypeDto> AddAmenityAsync(int id, AddAmenityDto input, CancellationToken ct = default)
    {
        var updated = await inner.AddAmenityAsync(id, input, ct);
        await InvalidateAsync(id, updated.HotelId, "RoomTypeAmenityAdded", ct);
        return updated;
    }

    public async Task RemoveAmenityAsync(int id, int amenityId, CancellationToken ct = default)
    {
        await inner.RemoveAmenityAsync(id, amenityId, ct);
        await InvalidateAsync(id, await HotelIdOfAsync(id, ct), "RoomTypeAmenityRemoved", ct);
    }

    public async Task<RoomDto> AddRoomAsync(int id, CreateRoomDto input, CancellationToken ct = default)
    {
        var room = await inner.AddRoomAsync(id, input, ct);
        await InvalidateAsync(id, await HotelIdOfAsync(id, ct), "RoomAdded", ct);
        return room;
    }

    public async Task SetRoomActiveAsync(int id, int roomId, bool active, CancellationToken ct = default)
    {
        await inner.SetRoomActiveAsync(id, roomId, active, ct);
        await InvalidateAsync(id, await HotelIdOfAsync(id, ct), active ? "RoomActivated" : "RoomDeactivated", ct);
    }

    private async Task<int?> HotelIdOfAsync(int roomTypeId, CancellationToken ct)
        => (await inner.GetByIdAsync(roomTypeId, ct)).HotelId;                       // напряму з БД, повз кеш

    /// <summary>Тип номера входить у картку готелю → інвалідуються обидва ключі.</summary>
    private Task InvalidateAsync(int roomTypeId, int? hotelId, string reason, CancellationToken ct)
        => hotelId is { } h
            ? cache.InvalidateAsync(reason, ct, CacheKeys.RoomType(roomTypeId), CacheKeys.Hotel(h))
            : cache.InvalidateAsync(reason, ct, CacheKeys.RoomType(roomTypeId));
}

public sealed class CachedAmenityService(AmenityService inner, ITwoLevelCache cache) : IAmenityService
{
    public async Task<IReadOnlyList<AmenityDto>> GetAllAsync(CancellationToken ct = default)
        => (await cache.GetOrCreateAsync<List<AmenityDto>>(CacheKeys.Amenities, CacheProfiles.Amenities,
            async c => (await inner.GetAllAsync(c)).ToList(), ct))!;

    // аналітичні запити (агрегації, «нещодавно додані») — не кешуються: мають бути актуальними
    public Task<IReadOnlyList<AmenityUsageDto>> GetUsageAsync(CancellationToken ct = default) => inner.GetUsageAsync(ct);

    public Task<IReadOnlyList<RecentlyAddedRoomTypeDto>> GetRecentlyAddedAsync(string code, DateTime? since, CancellationToken ct = default)
        => inner.GetRecentlyAddedAsync(code, since, ct);
}
