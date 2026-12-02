using StayHub.Catalog.Bll.Dtos;

namespace StayHub.Catalog.Bll.Abstractions;

public interface IHotelService
{
    Task<PagedResult<HotelDto>> GetListAsync(HotelQuery query, CancellationToken ct = default);
    Task<HotelDetailsDto> GetByIdAsync(int id, CancellationToken ct = default);
    Task<HotelDetailsDto> CreateAsync(CreateHotelDto input, CancellationToken ct = default);
    Task<HotelDetailsDto> UpdateAsync(int id, UpdateHotelDto input, CancellationToken ct = default);
    Task PublishAsync(int id, bool publish, CancellationToken ct = default);
    Task DeleteAsync(int id, CancellationToken ct = default);
}

public interface IRoomTypeService
{
    Task<PagedResult<RoomTypeDto>> GetListAsync(RoomTypeQuery query, CancellationToken ct = default);
    Task<RoomTypeDto> GetByIdAsync(int id, CancellationToken ct = default);
    Task<RoomTypeDto> CreateAsync(int hotelId, CreateRoomTypeDto input, CancellationToken ct = default);
    Task<RoomTypeDto> ChangePriceAsync(int id, ChangePriceDto input, CancellationToken ct = default);
    Task<RoomTypeDto> AddAmenityAsync(int id, AddAmenityDto input, CancellationToken ct = default);
    Task RemoveAmenityAsync(int id, int amenityId, CancellationToken ct = default);
    Task<RoomDto> AddRoomAsync(int id, CreateRoomDto input, CancellationToken ct = default);
    Task SetRoomActiveAsync(int id, int roomId, bool active, CancellationToken ct = default);
}

public interface IAmenityService
{
    Task<IReadOnlyList<AmenityDto>> GetAllAsync(CancellationToken ct = default);
    Task<IReadOnlyList<AmenityUsageDto>> GetUsageAsync(CancellationToken ct = default);
    Task<IReadOnlyList<RecentlyAddedRoomTypeDto>> GetRecentlyAddedAsync(string code, DateTime? since, CancellationToken ct = default);
}
