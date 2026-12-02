using Microsoft.EntityFrameworkCore;
using StayHub.Catalog.Dal.Abstractions;
using StayHub.Catalog.Domain.Entities;

namespace StayHub.Catalog.Dal.Repositories;

/// <summary>EAGER LOADING: картка готелю з усім пов'язаним — ОДНИМ SQL-запитом (JOIN).</summary>
public sealed class HotelRepository(CatalogDbContext context) : GenericRepository<Hotel>(context), IHotelRepository
{
    public Task<Hotel?> GetWithDetailsAsync(int id, bool asTracking = false, CancellationToken ct = default)
    {
        IQueryable<Hotel> query = Set
            .Include(h => h.Detail)                                                     // 1:1
            .Include(h => h.RoomTypes).ThenInclude(rt => rt.Rooms)                      // 1:N → 1:N
            .Include(h => h.RoomTypes).ThenInclude(rt => rt.RoomTypeAmenities)          // M:N
                .ThenInclude(rta => rta.Amenity);
        // Single query — режим EF Core за замовчуванням: усе вище виконується ОДНИМ SQL із JOIN
        // (AsSplitQuery не використовується, щоб продемонструвати eager loading одним запитом).

        if (!asTracking) query = query.AsNoTracking();
        return query.FirstOrDefaultAsync(h => h.Id == id, ct);
    }

    public Task<bool> ExistsBySlugAsync(string slug, int? excludeId = null, CancellationToken ct = default)
        => Set.AnyAsync(h => h.Slug == slug && (excludeId == null || h.Id != excludeId), ct);
}
