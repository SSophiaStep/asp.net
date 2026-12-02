using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MongoDB.Driver;
using StayHub.Reviews.Domain.Entities;
using StayHub.Reviews.Domain.ValueObjects;
using StayHub.Reviews.Infrastructure.Persistence;

namespace StayHub.Reviews.Infrastructure.Seeding;

public interface IDataSeeder
{
    /// <summary>Порядок виконання (менше — раніше).</summary>
    int Order { get; }

    Task SeedAsync(CancellationToken ct = default);
}

/// <summary>
/// Відгуки з Лаб. 01 + додаткові для пагінації. Ідемпотентно: якщо колекція не порожня — пропуск.
/// Bulk-вставка InsertManyAsync.
/// </summary>
public sealed class ReviewSeeder(MongoDbContext context, ILogger<ReviewSeeder> logger) : IDataSeeder
{
    public int Order => 1;

    public async Task SeedAsync(CancellationToken ct = default)
    {
        if (await context.Reviews.EstimatedDocumentCountAsync(cancellationToken: ct) > 0)
        {
            logger.LogInformation("Reviews seed skipped: collection is not empty");
            return;
        }

        var reviews = new List<Review>();

        // 1) «повний» підтверджений відгук: bookingId + stay, підоцінки, фото, коментарі
        var r1 = new Review(1, "Готель «Буковина»", new Author(4, "John Smith", "GB"), new Rating(5),
            "Просторий номер, смачний сніданок, до Резиденції 5 хвилин пішки.", "Чудовий готель у центрі",
            "Deluxe", TripType.Family, "uk", bookingId: 5,
            stay: new StayPeriod(new DateTime(2026, 11, 1), new DateTime(2026, 11, 5)));
        r1.SetSubRatings(new Dictionary<string, int> { ["cleanliness"] = 5, ["location"] = 5, ["service"] = 4, ["value"] = 5 });
        r1.AddPhoto("reviews/r1/room.jpg");
        r1.AddPhoto("reviews/r1/view.jpg");
        r1.AddComment("Адміністрація готелю", CommentKind.HotelReply, "Дякуємо! Чекаємо на вас знову.");
        r1.AddComment("Олена", CommentKind.Guest, "А паркінг є?");
        reviews.Add(r1);

        // 2) мінімальний відгук без бронювання, фото й підоцінок
        reviews.Add(new Review(1, "Готель «Буковина»", new Author(1, "Олена Коваль"), new Rating(4),
            "Гарне розташування, але тонкі стіни."));

        // 3) інший набір підоцінок (гнучка схема)
        var r3 = new Review(2, "Карпатські Зорі", new Author(2, "Андрій Мельник", "UA"), new Rating(5),
            "Шале з видом на гори, чан і сауна — відпочинок на 100%.", "Казка в горах", "Family Chalet",
            TripType.Friends, "uk");
        r3.SetSubRatings(new Dictionary<string, int> { ["nature"] = 5, ["sauna"] = 5, ["wifi"] = 3 });
        reviews.Add(r3);

        // 4) англомовний
        reviews.Add(new Review(3, "Lviv Old Town Inn", new Author(4, "John Smith", "GB"), new Rating(3),
            "Right on Rynok square. Beautiful building, but street noise until 2 am.", "Great location, noisy at night",
            tripType: TripType.Business, language: "en"));

        // 5) прихований модератором
        var r5 = new Review(1, "Готель «Буковина»", new Author(3, "Ірина Бондар"), new Rating(2),
            "Довго чекала на заселення.");
        r5.Hide();
        reviews.Add(r5);

        // додаткові відгуки для пагінації й агрегацій (готелі 4..12 з Каталогу Лаб. 03)
        var texts = new[]
        {
            "Чисто, тихо, привітний персонал.", "Сніданок міг бути кращим.", "Ідеально для відрядження.",
            "Чудовий вид з вікна.", "Ціна відповідає якості.", "Зручне розташування біля центру."
        };
        // назви — як у сідінгу Каталогу (Лаб. 03), Id 4..12
        var hotelNames = new[]
        {
            "Hotel Kyiv Center", "Dnipro River View", "Odesa Sea Breeze", "Kharkiv Business Inn", "Bukovel Ski Lodge",
            "Uzhhorod Castle Hotel", "Chernivtsi Hostel Cherry", "Lutsk Old Castle Rooms", "Ivano-Frankivsk Ratusha"
        };
        for (var i = 0; i < 18; i++)
        {
            var hotelId = 4 + i % 9;
            reviews.Add(new Review(hotelId, hotelNames[hotelId - 4], new Author(100 + i, $"Guest {100 + i}"),
                new Rating(1 + (i * 7 + 3) % 5), texts[i % texts.Length], tripType: (TripType)(i % 5), language: "uk"));
        }

        await context.Reviews.InsertManyAsync(reviews, cancellationToken: ct);
        logger.LogInformation("Reviews seeded: {Count} documents", reviews.Count);
    }
}

/// <summary>Обговорення + повідомлення (гібрид: прев'ю в discussions, повні тексти в messages).</summary>
public sealed class DiscussionSeeder(MongoDbContext context, ILogger<DiscussionSeeder> logger) : IDataSeeder
{
    public int Order => 2;

    public async Task SeedAsync(CancellationToken ct = default)
    {
        if (await context.Discussions.EstimatedDocumentCountAsync(cancellationToken: ct) > 0)
        {
            logger.LogInformation("Discussions seed skipped: collection is not empty");
            return;
        }

        var r1 = await context.Reviews.Find(r => r.HotelId == 1 && r.Author.GuestId == 4).FirstOrDefaultAsync(ct);

        var parking = new Discussion(1, "Готель «Буковина»", "Паркінг і заїзд автомобілем",
            new Author(1, "Олена Коваль"), ["parking", "car"], r1?.Id);
        var pets = new Discussion(2, "Карпатські Зорі", "Чи можна з собакою?", new Author(2, "Андрій Мельник"), ["pets"]);

        var messages = new List<Message>
        {
            new(parking.Id, new Author(1, "Олена Коваль"), "Чи є паркінг біля готелю?"),
            new(parking.Id, new Author(0, "Адміністрація готелю"),
                "Так, закритий паркінг на 20 місць, 150 грн/доба. Бронювати не потрібно.", isStaff: true),
            new(parking.Id, new Author(4, "John Smith", "GB"), "Підтверджую, паркувався без проблем."),
            new(pets.Id, new Author(2, "Андрій Мельник"), "Чи можна заселитися з собакою середнього розміру?"),
            new(pets.Id, new Author(0, "Карпатські Зорі"), "Так, у шале A1, доплата 200 грн/доба.", isStaff: true)
        };
        foreach (var m in messages)
            (m.DiscussionId == parking.Id ? parking : pets).RegisterMessage(m);
        pets.Close();

        await context.Discussions.InsertManyAsync([parking, pets], cancellationToken: ct);
        await context.Messages.InsertManyAsync(messages, cancellationToken: ct);

        if (r1 is not null)
        {
            r1.LinkDiscussion(parking.Id);
            await context.Reviews.ReplaceOneAsync(r => r.Id == r1.Id, r1, cancellationToken: ct);
        }

        logger.LogInformation("Discussions seeded: 2 discussions, {Count} messages", messages.Count);
    }
}

/// <summary>Запускає всі IDataSeeder під час старту (після IndexCreationService). Вимикається в production.</summary>
public sealed class DataSeedingHostedService(
    IServiceProvider services,
    IOptions<MongoDbOptions> options,
    IHostEnvironment environment,
    ILogger<DataSeedingHostedService> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken ct)
    {
        if (!options.Value.InitializeOnStartup || !options.Value.Seed || environment.IsProduction()) return;

        try
        {
            using var scope = services.CreateScope();
            foreach (var seeder in scope.ServiceProvider.GetServices<IDataSeeder>().OrderBy(s => s.Order))
                await seeder.SeedAsync(ct);
        }
        catch (Exception ex) when (ex is TimeoutException or MongoException)
        {
            logger.LogError(ex, "MongoDB seeding failed — database unavailable");
        }
    }

    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
}
