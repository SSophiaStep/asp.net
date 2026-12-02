using Microsoft.EntityFrameworkCore;
using StayHub.Catalog.Dal.Abstractions;
using StayHub.Catalog.Domain.Entities;

namespace StayHub.Catalog.Dal.Repositories;

/// <summary>
/// LINQ to Entities для «багато до багатьох» через ПРОМІЖНУ сутність RoomTypeAmenity
/// і її власне поле AddedAt (автоматичне M:N EF Core такого поля не має).
/// </summary>
public sealed class RoomTypeAmenityRepository(CatalogDbContext context)
    : GenericRepository<RoomTypeAmenity>(context), IRoomTypeAmenityRepository
{
    public async Task<IReadOnlyList<RoomTypeAmenity>> GetRecentlyAddedAsync(string amenityCode, DateTime since,
        CancellationToken ct = default)
        => await Set
            .Where(x => x.Amenity.Code == amenityCode && x.AddedAt >= since)
            .OrderByDescending(x => x.AddedAt)
            .Include(x => x.Amenity)
            .Include(x => x.RoomType).ThenInclude(rt => rt.Hotel)
            .AsNoTracking()
            .ToListAsync(ct);

    public async Task<IReadOnlyList<AmenityUsage>> GetUsageAsync(CancellationToken ct = default)
        => await Context.Amenities
            .OrderBy(a => a.Id)
            .Select(a => new AmenityUsage(
                a.Id,
                a.Code,
                a.Name,
                a.RoomTypeAmenities.Count(),
                a.RoomTypeAmenities.Max(x => (DateTime?)x.AddedAt)))
            .ToListAsync(ct);
}
