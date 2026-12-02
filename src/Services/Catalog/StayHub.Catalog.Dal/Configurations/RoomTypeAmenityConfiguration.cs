using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using StayHub.Catalog.Domain.Entities;

namespace StayHub.Catalog.Dal.Configurations;

/// <summary>Проміжна сутність M:N зі складеним ключем і власними полями.</summary>
public class RoomTypeAmenityConfiguration : IEntityTypeConfiguration<RoomTypeAmenity>
{
    public void Configure(EntityTypeBuilder<RoomTypeAmenity> builder)
    {
        builder.ToTable("RoomTypeAmenities", t => t.HasCheckConstraint("CK_RoomTypeAmenities_Charge",
            "([IsComplimentary] = 1 AND [ExtraCharge] IS NULL) OR ([IsComplimentary] = 0 AND [ExtraCharge] > 0)"));

        builder.HasKey(x => new { x.RoomTypeId, x.AmenityId });                // складений ключ
        builder.Property(x => x.AddedAt).HasColumnType("datetime2(3)").HasDefaultValueSql("SYSUTCDATETIME()");
        builder.Property(x => x.ExtraCharge).HasColumnType("decimal(18,2)");

        builder.HasOne(x => x.RoomType).WithMany(rt => rt.RoomTypeAmenities)
            .HasForeignKey(x => x.RoomTypeId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(x => x.Amenity).WithMany(a => a.RoomTypeAmenities)
            .HasForeignKey(x => x.AmenityId).OnDelete(DeleteBehavior.Cascade);

        // запит «типи номерів, куди нещодавно додано зручність» (RoomTypeAmenityRepository)
        builder.HasIndex(x => new { x.AmenityId, x.AddedAt }).HasDatabaseName("IX_RoomTypeAmenities_Amenity_AddedAt");
    }
}
