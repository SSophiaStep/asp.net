using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using StayHub.Catalog.Domain.Entities;

namespace StayHub.Catalog.Dal.Configurations;

public class HotelConfiguration : IEntityTypeConfiguration<Hotel>
{
    public void Configure(EntityTypeBuilder<Hotel> builder)
    {
        builder.ToTable("Hotels", t =>
        {
            t.HasCheckConstraint("CK_Hotels_StarRating", "[StarRating] BETWEEN 1 AND 5");
            t.HasCheckConstraint("CK_Hotels_AvgRating", "[AverageRating] IS NULL OR [AverageRating] BETWEEN 1 AND 5");
            t.HasCheckConstraint("CK_Hotels_ReviewsCount", "[ReviewsCount] >= 0");
        });
        builder.HasKey(h => h.Id);

        builder.Property(h => h.Name).IsRequired().HasMaxLength(200);
        builder.Property(h => h.Slug).IsRequired().HasMaxLength(200).IsUnicode(false);
        builder.Property(h => h.City).IsRequired().HasMaxLength(100);
        builder.Property(h => h.Address).IsRequired().HasMaxLength(300);
        builder.Property(h => h.AverageRating).HasColumnType("decimal(3,2)");
        builder.Property(h => h.ReviewsCount).HasDefaultValue(0);
        builder.Property(h => h.CreatedAt).HasColumnType("datetime2(3)").HasDefaultValueSql("SYSUTCDATETIME()");
        builder.Property(h => h.UpdatedAt).HasColumnType("datetime2(3)");
        builder.Property(h => h.RowVersion).IsRowVersion();                  // оптимістична конкурентність

        // унікальний індекс: slug — частина URL сторінки готелю
        builder.HasIndex(h => h.Slug).IsUnique();
        // запит «готелі міста за зірковістю» (фільтр і сортування в HotelsFilterSpec)
        builder.HasIndex(h => new { h.City, h.StarRating }).HasDatabaseName("IX_Hotels_City_Stars");
        // пошук за назвою
        builder.HasIndex(h => h.Name);

        builder.HasOne(h => h.Detail)                                        // 1:1
            .WithOne()
            .HasForeignKey<HotelDetail>(d => d.HotelId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(h => h.RoomTypes)                                    // 1:N
            .WithOne(rt => rt.Hotel)
            .HasForeignKey(rt => rt.HotelId)
            .OnDelete(DeleteBehavior.Restrict);                              // готель з типами номерів не видаляється каскадом

        builder.Navigation(h => h.RoomTypes).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}
