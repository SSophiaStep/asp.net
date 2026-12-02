using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using StayHub.Catalog.Domain.Entities;

namespace StayHub.Catalog.Dal.Configurations;

public class RoomTypeConfiguration : IEntityTypeConfiguration<RoomType>
{
    public void Configure(EntityTypeBuilder<RoomType> builder)
    {
        builder.ToTable("RoomTypes", t =>
        {
            t.HasCheckConstraint("CK_RoomTypes_Price", "[BasePrice] > 0");
            t.HasCheckConstraint("CK_RoomTypes_Capacity", "[Capacity] BETWEEN 1 AND 10");
            t.HasCheckConstraint("CK_RoomTypes_Area", "[AreaSqm] IS NULL OR [AreaSqm] > 0");
            t.HasCheckConstraint("CK_RoomTypes_BedType", "[BedType] IN ('Single', 'Double', 'Twin', 'King', 'Bunk')");
        });
        builder.HasKey(rt => rt.Id);

        builder.Property(rt => rt.Name).IsRequired().HasMaxLength(100);
        builder.Property(rt => rt.BasePrice).HasColumnType("decimal(18,2)");
        builder.Property(rt => rt.AreaSqm).HasColumnType("decimal(6,1)");
        builder.Property(rt => rt.BedType).IsRequired().HasMaxLength(30).HasDefaultValue("Double");
        builder.Property(rt => rt.CreatedAt).HasColumnType("datetime2(3)").HasDefaultValueSql("SYSUTCDATETIME()");
        builder.Property(rt => rt.UpdatedAt).HasColumnType("datetime2(3)");
        builder.Property(rt => rt.RowVersion).IsRowVersion();

        // назва типу унікальна в межах готелю
        builder.HasIndex(rt => new { rt.HotelId, rt.Name }).IsUnique();
        // запит «типи номерів у бюджеті й місткості» (RoomTypesFilterSpec)
        builder.HasIndex(rt => new { rt.BasePrice, rt.Capacity }).HasDatabaseName("IX_RoomTypes_Price_Capacity");

        builder.HasMany(rt => rt.Rooms)                                      // 1:N
            .WithOne(r => r.RoomType)
            .HasForeignKey(r => r.RoomTypeId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.Navigation(rt => rt.Rooms).UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.Navigation(rt => rt.RoomTypeAmenities).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}
