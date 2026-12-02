using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using StayHub.Catalog.Domain.Entities;

namespace StayHub.Catalog.Dal.Seeding;

/// <summary>
/// ПРОГРАМНИЙ сідінг (після MigrateAsync). Ідемпотентний: перед вставкою перевіряє наявність записів,
/// тому повторний запуск не створює дублів. Порядок — з дотриманням FK: довідник Amenities
/// (статичний HasData, уже в міграції) → готелі → деталі → типи номерів → номери → зручності типів.
/// Значення ті самі, що в Лаб. 01 (Project2.Catalog.Db/seed.sql).
/// </summary>
public static class DbInitializer
{
    public static async Task SeedAsync(CatalogDbContext db, ILogger logger, CancellationToken ct = default)
    {
        if (await db.Hotels.AnyAsync(ct))
        {
            logger.LogInformation("Catalog seed skipped: hotels already exist");
            return;
        }

        var amenities = await db.Amenities.ToDictionaryAsync(a => a.Code, ct);

        // ---------- Готель «Буковина» (Чернівці)
        var bukovyna = new Hotel("Готель «Буковина»", "bukovyna-chernivtsi", "Чернівці", "вул. Головна, 141", 4);
        bukovyna.SetDetail("Класичний готель у центрі Чернівців, 5 хв до Резиденції митрополитів.",
            new TimeSpan(14, 0, 0), new TimeSpan(12, 0, 0), "+380372000001", "info@bukovyna.example.com", 48.290000m, 25.935000m);
        bukovyna.ApplyRating(4.50m, 2);

        var standardDouble = bukovyna.AddRoomType("Standard Double", 2, 1800.00m, 18.0m, "Double");
        standardDouble.AddRoom("101", 1);
        standardDouble.AddRoom("102", 1);
        standardDouble.AddAmenity(amenities["wifi"], true, null);
        standardDouble.AddAmenity(amenities["air-cond"], true, null);
        standardDouble.AddAmenity(amenities["breakfast"], false, 250.00m);

        var deluxe = bukovyna.AddRoomType("Deluxe", 3, 2900.00m, 28.0m, "King");
        deluxe.AddRoom("201", 2);
        foreach (var code in new[] { "wifi", "air-cond", "minibar", "breakfast", "bathtub", "smart-tv" })
            deluxe.AddAmenity(amenities[code], true, null);

        // ---------- Карпатські Зорі (Яремче)
        var zori = new Hotel("Карпатські Зорі", "karpatski-zori-yaremche", "Яремче", "вул. Свободи, 25", 3);
        zori.SetDetail("Дерев'яні шале біля водоспаду Пробій, сауна та чан.",
            new TimeSpan(15, 0, 0), new TimeSpan(11, 0, 0), "+380343400002", "hello@zori.example.com", 48.453000m, 24.556000m);
        zori.ApplyRating(5.00m, 1);

        var chalet = zori.AddRoomType("Family Chalet", 4, 3500.00m, 45.0m, "Double");
        chalet.AddRoom("A1", 1);
        chalet.AddAmenity(amenities["wifi"], true, null);
        chalet.AddAmenity(amenities["breakfast"], true, null);
        chalet.AddAmenity(amenities["sauna"], false, 800.00m);
        chalet.AddAmenity(amenities["balcony"], true, null);

        var standard = zori.AddRoomType("Standard", 2, 1600.00m, 16.0m, "Twin");
        standard.AddRoom("B2", 2);
        standard.AddAmenity(amenities["wifi"], true, null);

        // ---------- Lviv Old Town Inn (Львів)
        var lviv = new Hotel("Lviv Old Town Inn", "lviv-old-town-inn", "Львів", "пл. Ринок, 10", 4);
        lviv.SetDetail("Бутик-готель у будинку XVIII ст. на площі Ринок.",
            new TimeSpan(14, 0, 0), new TimeSpan(12, 0, 0), "+380322000003", null, 49.841900m, 24.031600m);
        lviv.ApplyRating(3.00m, 1);

        var superior = lviv.AddRoomType("Superior King", 2, 2600.00m, 22.0m, "King");
        superior.AddRoom("12", 1);
        superior.AddRoom("14", 1);
        superior.AddAmenity(amenities["wifi"], true, null);
        superior.AddAmenity(amenities["air-cond"], true, null);
        superior.AddAmenity(amenities["minibar"], false, 300.00m);
        superior.AddAmenity(amenities["smart-tv"], true, null);

        // ---------- ще кілька готелів, щоб пагінація (page=2&pageSize=5) мала що показати
        var extra = new (string Name, string Slug, string City, string Address, byte Stars, decimal Price)[]
        {
            ("Hotel Kyiv Center", "hotel-kyiv-center", "Київ", "вул. Хрещатик, 1", 5, 4200m),
            ("Dnipro River View", "dnipro-river-view", "Дніпро", "наб. Перемоги, 15", 4, 2300m),
            ("Odesa Sea Breeze", "odesa-sea-breeze", "Одеса", "Французький бульвар, 33", 4, 2700m),
            ("Kharkiv Business Inn", "kharkiv-business-inn", "Харків", "пр. Науки, 9", 3, 1500m),
            ("Bukovel Ski Lodge", "bukovel-ski-lodge", "Буковель", "Поляниця, 120", 4, 3900m),
            ("Uzhhorod Castle Hotel", "uzhhorod-castle-hotel", "Ужгород", "вул. Капітульна, 2", 3, 1400m),
            ("Chernivtsi Hostel Cherry", "chernivtsi-hostel-cherry", "Чернівці", "вул. Кобилянської, 30", 2, 600m),
            ("Lutsk Old Castle Rooms", "lutsk-old-castle-rooms", "Луцьк", "вул. Кафедральна, 7", 3, 1200m),
            ("Ivano-Frankivsk Ratusha", "ivano-frankivsk-ratusha", "Івано-Франківськ", "пл. Ринок, 4", 4, 2100m)
        };

        var hotels = new List<Hotel> { bukovyna, zori, lviv };
        foreach (var e in extra)
        {
            var hotel = new Hotel(e.Name, e.Slug, e.City, e.Address, e.Stars);
            var roomType = hotel.AddRoomType("Standard", 2, e.Price, 20.0m, "Double");
            roomType.AddRoom("1", 1);
            roomType.AddAmenity(amenities["wifi"], true, null);
            hotels.Add(hotel);
        }

        db.Hotels.AddRange(hotels);
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Catalog seeded: {HotelsCount} hotels", hotels.Count);
    }
}
