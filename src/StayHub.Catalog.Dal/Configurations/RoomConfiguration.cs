using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using StayHub.Catalog.Domain.Entities;

namespace StayHub.Catalog.Dal.Configurations;

public class RoomConfiguration : IEntityTypeConfiguration<Room>
{
    public void Configure(EntityTypeBuilder<Room> builder)
    {
        builder.ToTable("Rooms", t => t.HasCheckConstraint("CK_Rooms_Floor", "[Floor] BETWEEN -2 AND 200"));
        builder.HasKey(r => r.Id);

        builder.Property(r => r.RoomNumber).IsRequired().HasMaxLength(10);
        builder.Property(r => r.CreatedAt).HasColumnType("datetime2(3)").HasDefaultValueSql("SYSUTCDATETIME()");

        // номер унікальний у межах типу; фільтр активних номерів
        builder.HasIndex(r => new { r.RoomTypeId, r.RoomNumber }).IsUnique();
        builder.HasIndex(r => r.IsActive).HasFilter("[IsActive] = 1").HasDatabaseName("IX_Rooms_Active");
    }
}
