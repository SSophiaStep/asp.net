extern alias aggregator;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.Extensions.Logging.Abstractions;
using aggregator::StayHub.Aggregator.Clients;
using aggregator::StayHub.Aggregator.Services;
using Bk = aggregator::StayHub.Bookings.Grpc;
using Ct = aggregator::StayHub.Catalog.Grpc;
using Rv = aggregator::StayHub.Reviews.Grpc;

namespace StayHub.Platform.Tests;

/// <summary>Aggregator Pattern поверх gRPC: паралельність, часткові відмови, узгодженість — без мережі.</summary>
public class AggregationServiceTests
{
    private static GrpcChannel Channel(string host, HttpMessageHandler handler)
        => GrpcChannel.ForAddress($"http://{host}", new GrpcChannelOptions { HttpHandler = handler });

    private static AggregationService Create(FakeGrpcService bookings, FakeGrpcService catalog, FakeGrpcService reviews) => new(
        new BookingsClient(new Bk.BookingsService.BookingsServiceClient(Channel("bookings-api", bookings)), NullLogger<BookingsClient>.Instance),
        new CatalogClient(new Ct.CatalogService.CatalogServiceClient(Channel("catalog-api", catalog)), NullLogger<CatalogClient>.Instance),
        new ReviewsClient(new Rv.ReviewsService.ReviewsServiceClient(Channel("reviews-api", reviews)), NullLogger<ReviewsClient>.Instance),
        NullLogger<AggregationService>.Instance);

    [Fact]
    public async Task All_services_available_returns_full_card_without_warnings()
    {
        var card = await Create(GrpcSample.Bookings(), GrpcSample.Catalog(), GrpcSample.Reviews()).GetBookingCardAsync(1, default);

        Assert.NotNull(card);
        Assert.Empty(card.Warnings);
        Assert.Equal("BK-0001", card.Booking.BookingNumber);
        Assert.Equal(5400m, card.Booking.TotalAmount);                       // DecimalValue → decimal без втрат
        Assert.Equal(new DateOnly(2026, 12, 20), card.Booking.CheckIn);      // Timestamp → DateOnly
        Assert.Equal(1, card.Booking.Rooms.Single().HotelId);
        var hotel = Assert.Single(card.Hotels);
        Assert.Equal("Чернівці", hotel.City);
        Assert.Equal(4.5, hotel.Rating!.Average);
        Assert.Single(hotel.LatestReviews!);
        Assert.All(card.Sources.Values, v => Assert.Equal("ok", v));
    }

    [Fact]
    public async Task Reviews_unavailable_returns_partial_card_with_single_warning_instead_of_error()
    {
        var card = await Create(GrpcSample.Bookings(), GrpcSample.Catalog(), GrpcSample.Down()).GetBookingCardAsync(1, default);

        Assert.NotNull(card);
        var hotel = Assert.Single(card.Hotels);
        Assert.Equal("Готель «Буковина»", hotel.Name);
        Assert.Null(hotel.Rating);
        Assert.Null(hotel.LatestReviews);
        var warning = Assert.Single(card.Warnings);                           // два невдалі виклики → одне попередження
        Assert.Contains("reviews-api", warning);
        Assert.Equal("unavailable", card.Sources["reviews-api"]);
    }

    [Fact]
    public async Task Catalog_unavailable_keeps_booking_and_reviews()
    {
        var card = await Create(GrpcSample.Bookings(), GrpcSample.Down(), GrpcSample.Reviews()).GetBookingCardAsync(1, default);

        var hotel = Assert.Single(card!.Hotels);
        Assert.Null(hotel.City);
        Assert.NotNull(hotel.Rating);
        Assert.Contains(card.Warnings, w => w.Contains("catalog-api"));
    }

    [Fact]
    public async Task Deadline_exceeded_is_handled_as_partial_failure()
    {
        // сервіс «висить» довше за дедлайн (3 с) → RpcException DeadlineExceeded → попередження
        var slowCatalog = GrpcSample.Catalog(hotels: async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
            return new Ct.HotelsReply();
        });

        var card = await Create(GrpcSample.Bookings(), slowCatalog, GrpcSample.Reviews()).GetBookingCardAsync(1, default);

        Assert.Contains(card!.Warnings, w => w.Contains("catalog-api"));
        Assert.NotNull(card.Hotels.Single().Rating);
    }

    [Fact]
    public async Task Catalog_and_reviews_are_called_in_parallel()
    {
        // Кожен виклик чекає, доки стартують усі три (hotels, rating, reviews). Послідовні виклики
        // ніколи б не дочекались → дедлайн → попередження. Паралельні — проходять без попереджень.
        var started = 0;
        var allStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task Barrier()
        {
            if (Interlocked.Increment(ref started) == 3) allStarted.SetResult();
            await allStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        }
        var catalog = GrpcSample.Catalog(hotels: async (r, _) =>
        {
            await Barrier();
            return new Ct.HotelsReply { Hotels = { GrpcSample.Hotel() } };
        });

        var card = await Create(GrpcSample.Bookings(), catalog, GrpcSample.Reviews(Barrier)).GetBookingCardAsync(1, default);

        Assert.Equal(3, started);
        Assert.Empty(card!.Warnings);
    }

    [Fact]
    public async Task Hotel_renamed_in_catalog_is_reported_as_consistency_warning()
    {
        var card = await Create(GrpcSample.Bookings(), GrpcSample.Catalog(name: "Bukovyna Hotel"), GrpcSample.Reviews())
            .GetBookingCardAsync(1, default);

        Assert.Contains(card!.Warnings, w => w.Contains("Bukovyna Hotel") && w.Contains("snapshot"));
    }

    [Fact]
    public async Task Grpc_NotFound_returns_null_and_bookings_down_throws_Unavailable()
    {
        Assert.Null(await Create(GrpcSample.Bookings(), GrpcSample.Catalog(), GrpcSample.Reviews()).GetBookingCardAsync(999, default));

        var ex = await Assert.ThrowsAsync<UpstreamUnavailableException>(() =>
            Create(GrpcSample.Down(), GrpcSample.Catalog(), GrpcSample.Reviews()).GetBookingCardAsync(1, default));
        Assert.Equal("bookings-api", ex.Service);
        Assert.IsType<RpcException>(ex.InnerException);                       // мережевий збій gRPC-клієнта
    }

    [Fact]
    public async Task Client_cancellation_is_not_swallowed_as_partial_failure()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var ex = await Assert.ThrowsAnyAsync<Exception>(() =>
            Create(GrpcSample.Bookings(), GrpcSample.Catalog(), GrpcSample.Reviews()).GetBookingCardAsync(1, cts.Token));
        Assert.True(ex is OperationCanceledException or RpcException { StatusCode: StatusCode.Cancelled });
    }

    [Fact]
    public async Task Hotel_overview_is_partial_when_reviews_down()
    {
        var overview = await Create(GrpcSample.Bookings(), GrpcSample.Catalog(), GrpcSample.Down()).GetHotelOverviewAsync(1, default);

        Assert.NotNull(overview);
        Assert.Equal(1800.5m, Assert.Single(overview.RoomTypes).BasePrice);    // units + nanos
        Assert.Null(overview.Hotel.Rating);
        Assert.Single(overview.Warnings);
    }
}
