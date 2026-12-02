using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;

namespace StayHub.Platform.Tests;

/// <summary>Підміна мікросервісу: відповідає за шляхом запиту, записує отримані запити (для перевірки заголовків).</summary>
public sealed class FakeService(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
{
    public ConcurrentQueue<HttpRequestMessage> Requests { get; } = new();

    /// <summary>Адреси на момент відправки (service discovery після відповіді повертає початковий URI).</summary>
    public ConcurrentQueue<Uri> SentTo { get; } = new();

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Requests.Enqueue(request);
        SentTo.Enqueue(request.RequestUri!);
        return respond(request, ct);
    }

    public static HttpResponseMessage Json(object body, HttpStatusCode status = HttpStatusCode.OK) => new(status)
    {
        Content = new StringContent(JsonSerializer.Serialize(body, new JsonSerializerOptions(JsonSerializerDefaults.Web)), Encoding.UTF8, "application/json")
    };

    public static HttpResponseMessage NotFound() => new(HttpStatusCode.NotFound);

    public static FakeService Down() => new((_, _) => throw new HttpRequestException("Connection refused (fake)"));
}

/// <summary>Тестові дані у форматі JSON відповідей bookings-api, catalog-api, reviews-api.</summary>
public static class Sample
{
    public static object Booking(long id = 1) => new
    {
        id, bookingNumber = $"BK-{id:0000}", guestId = 7, checkInDate = "2026-12-20T00:00:00", checkOutDate = "2026-12-23T00:00:00",
        nights = 3, status = "Paid", totalAmount = 5400m, paidAmount = 5400m, amountDue = 0m, currency = "UAH",
        createdAt = "2026-12-01T10:00:00",
        rooms = new[]
        {
            new { roomId = 101, hotelName = "Готель «Буковина»", roomNumber = "101", roomTypeName = "Standard Double",
                  pricePerNight = 1800m, nights = 3, lineTotal = 5400m }
        }
    };

    public static object Room(long id = 101, long hotelId = 1) => new
    {
        id, hotelId, hotelName = "Готель «Буковина»", roomNumber = "101", roomTypeName = "Standard Double", isActive = true
    };

    public static object Hotel(long id = 1, string name = "Готель «Буковина»") => new
    {
        id, name, slug = "bukovyna", city = "Чернівці", address = "вул. Головна, 141", starRating = 4, isPublished = true,
        roomTypes = new[] { new { id = 1, name = "Standard Double", capacity = 2, basePrice = 1800m, bedType = "Double" } }
    };

    public static object Rating(long hotelId = 1) => new
    {
        hotelId, hotelName = "Готель «Буковина»", averageRating = 4.5, reviewsCount = 2,
        distribution = new Dictionary<string, int> { ["5"] = 1, ["4"] = 1 },
        subRatingsAverage = new Dictionary<string, double> { ["location"] = 5 }
    };

    public static object Reviews(long hotelId = 1) => new
    {
        items = new[]
        {
            new { id = "6b0f82a3874ce075bb79a82e", hotelId, authorName = "Олена", rating = 4, title = (string?)null,
                  text = "Гарне розташування", helpfulVotes = 0, createdAt = "2026-12-01T10:00:00Z" }
        },
        totalCount = 1, page = 1, pageSize = 3
    };

    /// <summary>Повністю робочі сервіси (за шляхом запиту).</summary>
    public static Task<HttpResponseMessage> Healthy(HttpRequestMessage r, CancellationToken _)
    {
        var path = r.RequestUri!.AbsolutePath;
        return Task.FromResult(path switch
        {
            "/api/bookings/1" => FakeService.Json(Booking()),
            "/api/rooms/101" => FakeService.Json(Room()),
            "/api/hotels/1" => FakeService.Json(Hotel()),
            "/api/hotels/1/rating" => FakeService.Json(Rating()),
            "/api/reviews" => FakeService.Json(Reviews()),
            _ => FakeService.NotFound()
        });
    }
}
