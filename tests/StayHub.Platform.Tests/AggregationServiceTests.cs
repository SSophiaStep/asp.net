extern alias aggregator;
using Microsoft.Extensions.Logging.Abstractions;
using aggregator::StayHub.Aggregator.Clients;
using aggregator::StayHub.Aggregator.Services;

namespace StayHub.Platform.Tests;

/// <summary>Aggregator Pattern: паралельність, часткові відмови, узгодженість даних — без мережі.</summary>
public class AggregationServiceTests
{
    private static AggregationService Create(FakeService bookings, FakeService catalog, FakeService reviews) => new(
        new BookingsClient(new HttpClient(bookings) { BaseAddress = new("http://bookings-api") }, NullLogger<BookingsClient>.Instance),
        new CatalogClient(new HttpClient(catalog) { BaseAddress = new("http://catalog-api") }, NullLogger<CatalogClient>.Instance),
        new ReviewsClient(new HttpClient(reviews) { BaseAddress = new("http://reviews-api") }, NullLogger<ReviewsClient>.Instance),
        NullLogger<AggregationService>.Instance);

    private static FakeService Healthy() => new(Sample.Healthy);

    [Fact]
    public async Task All_services_available_returns_full_card_without_warnings()
    {
        var card = await Create(Healthy(), Healthy(), Healthy()).GetBookingCardAsync(1, default);

        Assert.NotNull(card);
        Assert.Empty(card.Warnings);
        Assert.Equal("BK-0001", card.Booking.BookingNumber);
        Assert.Equal(1, card.Booking.Rooms.Single().HotelId);
        var hotel = Assert.Single(card.Hotels);
        Assert.Equal("Чернівці", hotel.City);
        Assert.Equal(4.5, hotel.Rating!.Average);
        Assert.Single(hotel.LatestReviews!);
        Assert.All(card.Sources.Values, v => Assert.Equal("ok", v));
    }

    [Fact]
    public async Task Reviews_down_returns_partial_card_with_single_warning_instead_of_error()
    {
        var card = await Create(Healthy(), Healthy(), FakeService.Down()).GetBookingCardAsync(1, default);

        Assert.NotNull(card);
        var hotel = Assert.Single(card.Hotels);
        Assert.Equal("Готель «Буковина»", hotel.Name);                       // дані каталогу є
        Assert.Null(hotel.Rating);                                           // даних відгуків немає
        Assert.Null(hotel.LatestReviews);
        var warning = Assert.Single(card.Warnings);                          // два невдалі виклики → одне попередження
        Assert.Contains("reviews-api", warning);
        Assert.Equal("unavailable", card.Sources["reviews-api"]);
    }

    [Fact]
    public async Task Catalog_down_keeps_booking_and_reviews()
    {
        var card = await Create(Healthy(), FakeService.Down(), Healthy()).GetBookingCardAsync(1, default);

        var hotel = Assert.Single(card!.Hotels);
        Assert.Null(hotel.City);
        Assert.NotNull(hotel.Rating);
        Assert.Contains(card.Warnings, w => w.Contains("catalog-api"));
    }

    [Fact]
    public async Task Catalog_and_reviews_are_called_in_parallel()
    {
        // Кожен виклик чекає, доки стартують усі три (hotel, rating, reviews). Послідовні виклики
        // ніколи б не дочекались → таймаут → попередження. Паралельні — проходять без попереджень.
        var started = 0;
        var allStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<HttpResponseMessage> Barrier(HttpRequestMessage r, CancellationToken ct)
        {
            if (Interlocked.Increment(ref started) == 3) allStarted.SetResult();
            await allStarted.Task.WaitAsync(TimeSpan.FromSeconds(3), ct);
            return await Sample.Healthy(r, ct);
        }

        var card = await Create(Healthy(), new FakeService(Barrier), new FakeService(Barrier)).GetBookingCardAsync(1, default);

        Assert.Equal(3, started);
        Assert.Empty(card!.Warnings);
    }

    [Fact]
    public async Task Hotel_renamed_in_catalog_is_reported_as_consistency_warning()
    {
        var catalog = new FakeService((r, ct) => r.RequestUri!.AbsolutePath == "/api/hotels/1"
            ? Task.FromResult(FakeService.Json(Sample.Hotel(name: "Bukovyna Hotel")))
            : Sample.Healthy(r, ct));

        var card = await Create(Healthy(), catalog, Healthy()).GetBookingCardAsync(1, default);

        Assert.Contains(card!.Warnings, w => w.Contains("Bukovyna Hotel") && w.Contains("snapshot"));
    }

    [Fact]
    public async Task Unknown_booking_returns_null_and_bookings_down_throws_Unavailable()
    {
        Assert.Null(await Create(Healthy(), Healthy(), Healthy()).GetBookingCardAsync(999, default));

        var ex = await Assert.ThrowsAsync<UpstreamUnavailableException>(() =>
            Create(FakeService.Down(), Healthy(), Healthy()).GetBookingCardAsync(1, default));
        Assert.Equal("bookings-api", ex.Service);
    }

    [Fact]
    public async Task Client_cancellation_is_not_swallowed_as_partial_failure()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Create(Healthy(), Healthy(), Healthy()).GetBookingCardAsync(1, cts.Token));
    }

    [Fact]
    public async Task Hotel_overview_is_partial_when_reviews_down()
    {
        var overview = await Create(Healthy(), Healthy(), FakeService.Down()).GetHotelOverviewAsync(1, default);

        Assert.NotNull(overview);
        Assert.Single(overview.RoomTypes);
        Assert.Null(overview.Hotel.Rating);
        Assert.Single(overview.Warnings);
    }
}
