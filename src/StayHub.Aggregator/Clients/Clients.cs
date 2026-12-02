using Grpc.Core;
using StayHub.Aggregator.Models;
using BookingsGrpc = StayHub.Bookings.Grpc;
using CatalogGrpc = StayHub.Catalog.Grpc;
using ReviewsGrpc = StayHub.Reviews.Grpc;

namespace StayHub.Aggregator.Clients;

// ---------------------------------------------------------------------------------------------
// Лаб. 06: клієнти мікросервісів переведено з HTTP REST на gRPC. Згенеровані gRPC-клієнти
// (з тих самих .proto, що в сервісах) реєструються через AddGrpcClient з адресою за логічним іменем
// ("http://_grpc.catalog-api" — endpoint "grpc" ресурсу catalog-api). Вони створюються тією ж
// фабрикою HttpClient, тож service discovery, resilience і CorrelationIdHandler зі ServiceDefaults
// діють і тут: X-Correlation-Id потрапляє в метадані кожного gRPC-виклику без окремого коду.
// Обгортки нижче перетворюють gRPC-повідомлення на моделі агрегатора (контракт DTO з Лаб. 05 не змінився).
// ---------------------------------------------------------------------------------------------

public static class ServiceNames
{
    public const string Bookings = "bookings-api";
    public const string Catalog = "catalog-api";
    public const string Reviews = "reviews-api";

    /// <summary>Адреса gRPC-endpoint для service discovery: схема://_ім'я-endpoint.ім'я-ресурсу.</summary>
    public static Uri Grpc(string service) => new($"http://_grpc.{service}");
}

/// <summary>Спільна логіка: дедлайн на кожен виклик, NOT_FOUND → null, тривалість у логах.</summary>
public abstract class ServiceClient(ILogger logger, string serviceName)
{
    /// <summary>
    /// gRPC-дедлайн (Лаб. 07: узгоджено із загальним таймаутом політики сервісу): сервер теж бачить його
    /// й скасовує роботу, якщо клієнт уже не чекає; gRPC-повтори вкладаються в цей самий дедлайн.
    /// </summary>
    public TimeSpan Deadline { get; } = Resilience.ServicePolicies.For(serviceName).Deadline;

    public string ServiceName => serviceName;

    protected async Task<T?> CallAsync<T>(string method, Func<CallOptions, AsyncUnaryCall<T>> call, CancellationToken ct)
        where T : class
    {
        logger.LogInformation("Calling {Service} gRPC {GrpcMethod}", serviceName, method);
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            var result = await call(new CallOptions(deadline: DateTime.UtcNow.Add(Deadline), cancellationToken: ct));
            logger.LogInformation("{Service} gRPC {GrpcMethod} responded {GrpcStatus} in {ElapsedMs:0} ms",
                serviceName, method, StatusCode.OK, System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            return result;
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.NotFound)
        {
            logger.LogInformation("{Service} gRPC {GrpcMethod} responded {GrpcStatus} in {ElapsedMs:0} ms",
                serviceName, method, ex.StatusCode, System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            return null;
        }
    }

    protected static decimal ToDecimal(BookingsGrpc.DecimalValue? v) => v is null ? 0m : v.Units + v.Nanos / 1_000_000_000m;
    protected static decimal ToDecimal(CatalogGrpc.DecimalValue? v) => v is null ? 0m : v.Units + v.Nanos / 1_000_000_000m;
}

public class BookingsClient(BookingsGrpc.BookingsService.BookingsServiceClient grpc, ILogger<BookingsClient> logger)
    : ServiceClient(logger, ServiceNames.Bookings)
{
    public virtual async Task<BookingResponse?> GetBookingAsync(long id, CancellationToken ct)
    {
        var b = await CallAsync("GetBooking", o => grpc.GetBookingAsync(new BookingsGrpc.GetBookingRequest { Id = id }, o), ct);
        return b is null ? null : new BookingResponse(
            b.Id, b.BookingNumber, b.GuestId, b.CheckInDate.ToDateTime(), b.CheckOutDate.ToDateTime(), b.Nights, b.Status,
            ToDecimal(b.TotalAmount), ToDecimal(b.PaidAmount), ToDecimal(b.AmountDue), b.Currency, b.CreatedAt.ToDateTime(),
            b.Rooms.Select(r => new BookingRoomResponse(r.RoomId, r.HotelName, r.RoomNumber, r.RoomTypeName,
                ToDecimal(r.PricePerNight), (short)r.Nights, ToDecimal(r.LineTotal))).ToList());
    }

    /// <summary>Усі номери бронювання одним викликом (замість N HTTP-запитів у Лаб. 05).</summary>
    public virtual async Task<IReadOnlyList<RoomResponse>?> GetRoomsAsync(IEnumerable<long> ids, CancellationToken ct)
    {
        var request = new BookingsGrpc.GetRoomsByIdsRequest();
        request.Ids.AddRange(ids);
        var reply = await CallAsync("GetRoomsByIds", o => grpc.GetRoomsByIdsAsync(request, o), ct);
        return reply?.Rooms.Select(r => new RoomResponse(r.Id, r.HotelId, r.HotelName, r.RoomNumber, r.RoomTypeName, r.IsActive)).ToList();
    }
}

public class CatalogClient(CatalogGrpc.CatalogService.CatalogServiceClient grpc, ILogger<CatalogClient> logger)
    : ServiceClient(logger, ServiceNames.Catalog)
{
    public virtual async Task<HotelResponse?> GetHotelAsync(long hotelId, CancellationToken ct)
    {
        var h = await CallAsync("GetHotel", o => grpc.GetHotelAsync(new CatalogGrpc.GetHotelRequest { Id = (int)hotelId }, o), ct);
        return h is null ? null : ToResponse(h);
    }

    public virtual async Task<IReadOnlyList<HotelResponse>?> GetHotelsAsync(IEnumerable<long> hotelIds, CancellationToken ct)
    {
        var request = new CatalogGrpc.GetHotelsByIdsRequest();
        request.Ids.AddRange(hotelIds.Select(id => (int)id));
        var reply = await CallAsync("GetHotelsByIds", o => grpc.GetHotelsByIdsAsync(request, o), ct);
        return reply?.Hotels.Select(ToResponse).ToList() ?? [];
    }

    private static HotelResponse ToResponse(CatalogGrpc.HotelReply h) => new(
        h.Id, h.Name, h.Slug, h.City, h.Address, (byte)h.StarRating, h.IsPublished,
        h.RoomTypes.Select(rt => new RoomTypeResponse(rt.Id, rt.Name, (byte)rt.Capacity, ToDecimal(rt.BasePrice), rt.BedType)).ToList());
}

public class ReviewsClient(ReviewsGrpc.ReviewsService.ReviewsServiceClient grpc, ILogger<ReviewsClient> logger)
    : ServiceClient(logger, ServiceNames.Reviews)
{
    public virtual async Task<HotelRatingResponse?> GetHotelRatingAsync(long hotelId, CancellationToken ct)
    {
        var r = await CallAsync("GetHotelRating", o => grpc.GetHotelRatingAsync(new ReviewsGrpc.HotelRequest { HotelId = hotelId }, o), ct);
        return r is null ? null : new HotelRatingResponse(r.HotelId, r.AverageRating, r.ReviewsCount, null,
            r.SubRatings.ToDictionary(p => p.Key, p => p.Value));
    }

    public virtual async Task<ReviewsPageResponse?> GetLatestReviewsAsync(long hotelId, int count, CancellationToken ct)
    {
        var reply = await CallAsync("GetLatestReviews", o => grpc.GetLatestReviewsAsync(
            new ReviewsGrpc.LatestReviewsRequest { HotelId = hotelId, Count = count }, o), ct);
        return reply is null ? null : new ReviewsPageResponse(
            reply.Items.Select(i => new ReviewItemResponse(i.Id, i.HotelId, i.AuthorName, i.Rating,
                i.HasTitle ? i.Title : null, i.Text, i.HelpfulVotes, i.CreatedAt.ToDateTime())).ToList(),
            reply.TotalCount);
    }
}
