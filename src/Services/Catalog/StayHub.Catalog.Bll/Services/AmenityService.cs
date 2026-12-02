using AutoMapper;
using StayHub.Catalog.Bll.Abstractions;
using StayHub.Catalog.Bll.Dtos;
using StayHub.Catalog.Dal.Abstractions;
using StayHub.Catalog.Domain.Exceptions;

namespace StayHub.Catalog.Bll.Services;

public sealed class AmenityService(IUnitOfWork uow, IMapper mapper) : IAmenityService
{
    public async Task<IReadOnlyList<AmenityDto>> GetAllAsync(CancellationToken ct = default)
        => mapper.Map<List<AmenityDto>>((await uow.Amenities.GetAllAsync(ct)).OrderBy(a => a.Id));

    public async Task<IReadOnlyList<AmenityUsageDto>> GetUsageAsync(CancellationToken ct = default)
        => mapper.Map<List<AmenityUsageDto>>(await uow.RoomTypeAmenities.GetUsageAsync(ct));

    public async Task<IReadOnlyList<RecentlyAddedRoomTypeDto>> GetRecentlyAddedAsync(string code, DateTime? since,
        CancellationToken ct = default)
    {
        var normalized = code.Trim().ToLowerInvariant();
        var amenities = await uow.Amenities.GetAllAsync(ct);                 // довідник з 8 записів
        if (amenities.All(a => a.Code != normalized))
            throw new EntityNotFoundException($"Amenity '{code}' not found");

        var from = since ?? DateTime.UtcNow.AddDays(-30);
        var links = await uow.RoomTypeAmenities.GetRecentlyAddedAsync(normalized, from, ct);
        return mapper.Map<List<RecentlyAddedRoomTypeDto>>(links);
    }
}
