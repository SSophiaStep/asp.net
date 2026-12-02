using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using StayHub.Catalog.Domain.Entities;

namespace StayHub.Catalog.Dal.Configurations;

/// <summary>1:1 з Hotels: HotelId — одночасно PK і FK.</summary>
public class HotelDetailConfiguration : IEntityTypeConfiguration<HotelDetail>
{
    public void Configure(EntityTypeBuilder<HotelDetail> builder)
    {
        builder.ToTable("HotelDetails", t =>
        {
            t.HasCheckConstraint("CK_HotelDetails_Lat", "[Latitude] IS NULL OR [Latitude] BETWEEN -90 AND 90");
            t.HasCheckConstraint("CK_HotelDetails_Lon", "[Longitude] IS NULL OR [Longitude] BETWEEN -180 AND 180");
        });
        builder.HasKey(d => d.HotelId);
        builder.Property(d => d.HotelId).ValueGeneratedNever();

        builder.Property(d => d.Description).HasMaxLength(4000);
        builder.Property(d => d.CheckInTime).HasColumnType("time(0)");
        builder.Property(d => d.CheckOutTime).HasColumnType("time(0)");
        builder.Property(d => d.Phone).HasMaxLength(30);
        builder.Property(d => d.Email).HasMaxLength(256);
        builder.Property(d => d.Latitude).HasColumnType("decimal(9,6)");
        builder.Property(d => d.Longitude).HasColumnType("decimal(9,6)");
    }
}
