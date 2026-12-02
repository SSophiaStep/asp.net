using Microsoft.EntityFrameworkCore;
using StayHub.Catalog.Dal.Abstractions;
using StayHub.Catalog.Domain.Entities;

namespace StayHub.Catalog.Dal.Repositories;

/// <summary>
/// EXPLICIT LOADING: основна сутність завантажується окремо, а пов'язані дані — окремим запитом
/// лише тоді, коли вони справді потрібні (Entry(...).Collection(...).LoadAsync()).
/// </summary>
public sealed class RoomTypeRepository(CatalogDbContext context) : GenericRepository<RoomType>(context), IRoomTypeRepository
{
    public async Task<RoomType?> GetWithAmenitiesAsync(int id, CancellationToken ct = default)
    {
        var roomType = await Set
            .Include(rt => rt.Hotel)                                   // назва готелю для DTO (той самий 1-й запит)
            .FirstOrDefaultAsync(rt => rt.Id == id, ct);               // 1-й запит
        if (roomType is null) return null;

        await Context.Entry(roomType)
            .Collection(rt => rt.RoomTypeAmenities)
            .Query()
            .Include(rta => rta.Amenity)
            .LoadAsync(ct);                                            // 2-й запит
        return roomType;
    }

    public async Task<RoomType?> GetWithRoomsAsync(int id, CancellationToken ct = default)
    {
        var roomType = await Set
            .Include(rt => rt.Hotel)
            .FirstOrDefaultAsync(rt => rt.Id == id, ct);               // 1-й запит
        if (roomType is null) return null;

        await Context.Entry(roomType).Collection(rt => rt.Rooms).LoadAsync(ct);   // 2-й запит
        return roomType;
    }

    public Task<bool> RoomNumberExistsInHotelAsync(int hotelId, string roomNumber, CancellationToken ct = default)
        => Context.Rooms.AnyAsync(r => r.RoomType.HotelId == hotelId && r.RoomNumber == roomNumber, ct);
}
