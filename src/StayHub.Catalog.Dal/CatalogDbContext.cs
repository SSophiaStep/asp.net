using Microsoft.EntityFrameworkCore;
using StayHub.Catalog.Domain.Entities;

namespace StayHub.Catalog.Dal;

/// <summary>
/// Контекст бази Каталогу (Проєкт №2 з Лаб. 01), Code-First.
/// Конфігурації сутностей — окремі класи IEntityTypeConfiguration&lt;T&gt; у папці Configurations,
/// підключаються централізовано в OnModelCreating.
/// </summary>
public class CatalogDbContext(DbContextOptions<CatalogDbContext> options) : DbContext(options)
{
    public DbSet<Hotel> Hotels => Set<Hotel>();
    public DbSet<HotelDetail> HotelDetails => Set<HotelDetail>();
    public DbSet<RoomType> RoomTypes => Set<RoomType>();
    public DbSet<Room> Rooms => Set<Room>();
    public DbSet<Amenity> Amenities => Set<Amenity>();
    public DbSet<RoomTypeAmenity> RoomTypeAmenities => Set<RoomTypeAmenity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.ApplyConfigurationsFromAssembly(typeof(CatalogDbContext).Assembly);
}
