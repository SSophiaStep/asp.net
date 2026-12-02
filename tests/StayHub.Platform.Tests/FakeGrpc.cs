extern alias aggregator;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Bk = aggregator::StayHub.Bookings.Grpc;
using Ct = aggregator::StayHub.Catalog.Grpc;
using Rv = aggregator::StayHub.Reviews.Grpc;

namespace StayHub.Platform.Tests;

/// <summary>
/// Фейковий gRPC-сервер на рівні HttpMessageHandler: розбирає кадр запиту (5 байт префікса + protobuf),
/// повертає кадр відповіді з trailers grpc-status. Справжній Grpc.Net.Client, без мережі.
/// </summary>
public sealed class FakeGrpcService : HttpMessageHandler
{
    private readonly Dictionary<string, Func<byte[], CancellationToken, Task<IMessage>>> _routes = new();

    public bool Down { get; set; }

    /// <summary>Скільки найближчих викликів відповісти статусом UNAVAILABLE (тимчасовий збій для перевірки gRPC retry).</summary>
    public int FailNextWithUnavailable { get; set; }
    public ConcurrentQueue<HttpRequestMessage> Requests { get; } = new();
    public ConcurrentQueue<Uri> SentTo { get; } = new();

    public FakeGrpcService On<TReq, TRes>(string path, Func<TReq, CancellationToken, Task<TRes>> handler)
        where TReq : IMessage<TReq>, new() where TRes : IMessage
    {
        var parser = new MessageParser<TReq>(() => new TReq());
        _routes[path] = async (bytes, ct) => await handler(parser.ParseFrom(bytes), ct);
        return this;
    }

    public FakeGrpcService On<TReq, TRes>(string path, Func<TReq, TRes> handler)
        where TReq : IMessage<TReq>, new() where TRes : IMessage
        => On<TReq, TRes>(path, (r, _) => Task.FromResult(handler(r)));

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Requests.Enqueue(request);
        SentTo.Enqueue(request.RequestUri!);
        if (Down)                                            // як зупинений сервіс: відмова на рівні TCP
            throw new HttpRequestException("Connection refused (fake)",
                new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.ConnectionRefused));

        if (FailNextWithUnavailable > 0 && !request.RequestUri!.AbsolutePath.StartsWith("/grpc.health"))
        {
            FailNextWithUnavailable--;
            return TrailersOnly(StatusCode.Unavailable, "temporarily unavailable (fake)");
        }

        var body = await request.Content!.ReadAsByteArrayAsync(ct);
        var payload = body.Length >= 5 ? body[5..] : [];
        if (!_routes.TryGetValue(request.RequestUri!.AbsolutePath, out var route))
            return TrailersOnly(StatusCode.Unimplemented, "unknown method");

        try
        {
            var reply = (await route(payload, ct)).ToByteArray();
            var frame = new byte[5 + reply.Length];
            BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(1, 4), (uint)reply.Length);
            reply.CopyTo(frame, 5);

            var response = new HttpResponseMessage(HttpStatusCode.OK) { Version = HttpVersion.Version20, Content = new ByteArrayContent(frame) };
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/grpc");
            response.TrailingHeaders.Add("grpc-status", "0");
            return response;
        }
        catch (RpcException ex)
        {
            return TrailersOnly(ex.StatusCode, ex.Status.Detail);
        }
    }

    private static HttpResponseMessage TrailersOnly(StatusCode code, string message)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Version = HttpVersion.Version20, Content = new ByteArrayContent([]) };
        response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/grpc");
        response.Headers.Add("grpc-status", ((int)code).ToString());
        response.Headers.Add("grpc-message", message);
        return response;
    }
}

/// <summary>Шляхи gRPC-методів і тестові відповіді сервісів.</summary>
public static class GrpcSample
{
    public const string GetBooking = "/stayhub.bookings.v1.BookingsService/GetBooking";
    public const string GetRooms = "/stayhub.bookings.v1.BookingsService/GetRoomsByIds";
    public const string GetHotel = "/stayhub.catalog.v1.CatalogService/GetHotel";
    public const string GetHotels = "/stayhub.catalog.v1.CatalogService/GetHotelsByIds";
    public const string GetRating = "/stayhub.reviews.v1.ReviewsService/GetHotelRating";
    public const string GetLatest = "/stayhub.reviews.v1.ReviewsService/GetLatestReviews";

    private static Timestamp Ts(int y, int m, int d) => Timestamp.FromDateTime(new DateTime(y, m, d, 0, 0, 0, DateTimeKind.Utc));

    public static Bk.BookingReply Booking(long id = 1) => new()
    {
        Id = id, BookingNumber = $"BK-{id:0000}", GuestId = 7, CheckInDate = Ts(2026, 12, 20), CheckOutDate = Ts(2026, 12, 23),
        Nights = 3, Status = "Paid", TotalAmount = new() { Units = 5400 }, PaidAmount = new() { Units = 5400 }, AmountDue = new(),
        Currency = "UAH", CreatedAt = Ts(2026, 12, 1),
        Rooms = { new Bk.BookingRoomReply { RoomId = 101, HotelName = "Готель «Буковина»", RoomNumber = "101",
            RoomTypeName = "Standard Double", PricePerNight = new() { Units = 1800 }, Nights = 3, LineTotal = new() { Units = 5400 } } }
    };

    public static Ct.HotelReply Hotel(int id = 1, string name = "Готель «Буковина»") => new()
    {
        Id = id, Name = name, Slug = "bukovyna", City = "Чернівці", Address = "вул. Головна, 141", StarRating = 4, IsPublished = true,
        RoomTypes = { new Ct.RoomTypeReply { Id = 1, Name = "Standard Double", Capacity = 2, BasePrice = new() { Units = 1800, Nanos = 500_000_000 }, BedType = "Double" } }
    };

    public const string HealthCheck = "/grpc.health.v1.Health/Check";

    /// <summary>Стандартний gRPC Health Checking Protocol: SERVING.</summary>
    public static FakeGrpcService WithHealth(this FakeGrpcService fake) => fake.On<Grpc.Health.V1.HealthCheckRequest, Grpc.Health.V1.HealthCheckResponse>(
        HealthCheck, _ => new Grpc.Health.V1.HealthCheckResponse { Status = Grpc.Health.V1.HealthCheckResponse.Types.ServingStatus.Serving });

    public static FakeGrpcService Bookings() => new FakeGrpcService().WithHealth()
        .On<Bk.GetBookingRequest, Bk.BookingReply>(GetBooking, r =>
            r.Id == 1 ? Booking() : throw new RpcException(new Status(StatusCode.NotFound, $"Booking {r.Id} not found")))
        .On<Bk.GetRoomsByIdsRequest, Bk.RoomsReply>(GetRooms, r => new Bk.RoomsReply
        {
            Rooms = { r.Ids.Where(id => id == 101).Select(id => new Bk.RoomReply
                { Id = id, HotelId = 1, HotelName = "Готель «Буковина»", RoomNumber = "101", RoomTypeName = "Standard Double", IsActive = true }) }
        });

    public static FakeGrpcService Catalog(string name = "Готель «Буковина»",
        Func<Ct.GetHotelsByIdsRequest, CancellationToken, Task<Ct.HotelsReply>>? hotels = null) => new FakeGrpcService().WithHealth()
        .On<Ct.GetHotelRequest, Ct.HotelReply>(GetHotel, r =>
            r.Id == 1 ? Hotel(name: name) : throw new RpcException(new Status(StatusCode.NotFound, $"Hotel {r.Id} not found")))
        .On(GetHotels, hotels ?? ((r, _) => Task.FromResult(new Ct.HotelsReply { Hotels = { r.Ids.Where(id => id == 1).Select(id => Hotel(id, name)) } })));

    public static FakeGrpcService Reviews(Func<Task>? beforeEachCall = null) => new FakeGrpcService().WithHealth()
        .On<Rv.HotelRequest, Rv.HotelRatingReply>(GetRating, async (r, _) =>
        {
            if (beforeEachCall is not null) await beforeEachCall();
            return new Rv.HotelRatingReply { HotelId = r.HotelId, AverageRating = 4.5, ReviewsCount = 2, SubRatings = { ["location"] = 5 } };
        })
        .On<Rv.LatestReviewsRequest, Rv.ReviewsReply>(GetLatest, async (r, _) =>
        {
            if (beforeEachCall is not null) await beforeEachCall();
            return new Rv.ReviewsReply
            {
                TotalCount = 1,
                Items = { new Rv.ReviewItem { Id = "6b0f82a3874ce075bb79a82e", HotelId = r.HotelId, AuthorName = "Олена", Rating = 4,
                    Text = "Гарне розташування", CreatedAt = Ts(2026, 12, 1) } }
            };
        });

    public static FakeGrpcService Down() => new() { Down = true };
}
