using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using StayHub.Catalog.Dal.Abstractions;
using StayHub.Catalog.Dal.Repositories;
using StayHub.Catalog.Domain.Entities;
using StayHub.Catalog.Domain.Exceptions;

namespace StayHub.Catalog.Dal;

/// <summary>
/// Unit of Work: усі репозиторії працюють з ОДНИМ DbContext (Scoped — один на HTTP-запит).
/// Репозиторії лише додають/змінюють/видаляють сутності в контексті; SaveChangesAsync викликається
/// ОДИН раз наприкінці бізнес-операції — EF Core зберігає всі зміни в одній транзакції.
/// (У eShop цю роль виконує сам OrderingContext, що реалізує IUnitOfWork.)
/// </summary>
public sealed class UnitOfWork : IUnitOfWork
{
    private readonly CatalogDbContext _context;

    public UnitOfWork(CatalogDbContext context)
    {
        _context = context;
        Hotels = new HotelRepository(context);
        RoomTypes = new RoomTypeRepository(context);
        RoomTypeAmenities = new RoomTypeAmenityRepository(context);
        Amenities = new GenericRepository<Amenity>(context);
        Rooms = new GenericRepository<Room>(context);
    }

    public IHotelRepository Hotels { get; }
    public IRoomTypeRepository RoomTypes { get; }
    public IRoomTypeAmenityRepository RoomTypeAmenities { get; }
    public IGenericRepository<Amenity> Amenities { get; }
    public IGenericRepository<Room> Rooms { get; }

    public async Task<int> SaveChangesAsync(CancellationToken ct = default)
    {
        try
        {
            return await _context.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new ConflictException("The record was modified by another user. Reload and retry.", ex);
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 2601 or 2627 })
        {
            throw new ConflictException("Record with the same unique key already exists", ex);
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 547 })
        {
            throw new ConflictException("Operation violates a data constraint (FOREIGN KEY / CHECK)", ex);
        }
    }
}
