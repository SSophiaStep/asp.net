using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using StayHub.Catalog.Domain.Entities;

namespace StayHub.Catalog.Dal.Configurations;

public class AmenityConfiguration : IEntityTypeConfiguration<Amenity>
{
    public void Configure(EntityTypeBuilder<Amenity> builder)
    {
        builder.ToTable("Amenities", t =>
            t.HasCheckConstraint("CK_Amenities_Category", "[Category] IN ('Room', 'Bathroom', 'Tech', 'Food', 'Wellness')"));
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).ValueGeneratedNever();                   // фіксовані Id довідника

        builder.Property(a => a.Code).IsRequired().HasMaxLength(40).IsUnicode(false);
        builder.Property(a => a.Name).IsRequired().HasMaxLength(100);
        builder.Property(a => a.Category).IsRequired().HasMaxLength(30);
        builder.HasIndex(a => a.Code).IsUnique();

        builder.Navigation(a => a.RoomTypeAmenities).UsePropertyAccessMode(PropertyAccessMode.Field);

        // СТАТИЧНИЙ (модельний) сідінг довідника з фіксованими Id — потрапляє в міграцію
        builder.HasData(
            new Amenity(1, "wifi", "Wi-Fi", "Tech"),
            new Amenity(2, "air-cond", "Кондиціонер", "Room"),
            new Amenity(3, "minibar", "Мінібар", "Food"),
            new Amenity(4, "breakfast", "Сніданок", "Food"),
            new Amenity(5, "bathtub", "Ванна", "Bathroom"),
            new Amenity(6, "sauna", "Сауна", "Wellness"),
            new Amenity(7, "smart-tv", "Smart TV", "Tech"),
            new Amenity(8, "balcony", "Балкон", "Room"));
    }
}
