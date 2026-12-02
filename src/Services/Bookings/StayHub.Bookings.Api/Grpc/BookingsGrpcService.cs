using StayHub.Security;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using StayHub.Bookings.Bll.Abstractions;
using StayHub.Bookings.Bll.Dtos;
using StayHub.Bookings.Domain.Exceptions;
using StayHub.Bookings.Grpc;

namespace StayHub.Bookings.Api.Grpc;

/// <summary>
/// gRPC-адаптер над BLL Лаб. 02 (IBookingService, IRoomService) — для внутрішніх викликів Aggregator.
/// NotFoundException → NOT_FOUND, ValidationException / некоректні аргументи → INVALID_ARGUMENT.
/// </summary>
[RequirePermission(Permissions.OrdersRead)]                         // Лаб. 09: Aggregator — токен Client Credentials (orders.read)
public sealed class BookingsGrpcService(IBookingService bookings, IRoomService rooms, ILogger<BookingsGrpcService> logger)
    : BookingsService.BookingsServiceBase
{
    public const int MaxIdsPerRequest = 50;

    public override async Task<BookingReply> GetBooking(GetBookingRequest request, ServerCallContext context)
    {
        if (request.Id <= 0)
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Id must be positive"));
        try
        {
            return ToReply(await bookings.GetByIdAsync(request.Id, context.CancellationToken));
        }
        catch (NotFoundException ex)
        {
            throw new RpcException(new Status(StatusCode.NotFound, ex.Message));
        }
        catch (ForbiddenException ex)
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied, ex.Message));
        }
        catch (ValidationException ex)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, ex.Message));
        }
    }

    public override async Task<RoomsReply> GetRoomsByIds(GetRoomsByIdsRequest request, ServerCallContext context)
    {
        if (request.Ids.Count is 0 or > MaxIdsPerRequest)
            throw new RpcException(new Status(StatusCode.InvalidArgument, $"Provide 1..{MaxIdsPerRequest} ids"));
        if (request.Ids.Any(id => id <= 0))
            throw new RpcException(new Status(StatusCode.InvalidArgument, "All ids must be positive"));

        var reply = new RoomsReply();
        foreach (var id in request.Ids.Distinct())
        {
            try
            {
                var r = await rooms.GetByIdAsync(id, context.CancellationToken);
                reply.Rooms.Add(new RoomReply
                {
                    Id = r.Id, HotelId = r.HotelId, HotelName = r.HotelName, RoomNumber = r.RoomNumber,
                    RoomTypeName = r.RoomTypeName, IsActive = r.IsActive
                });
            }
            catch (NotFoundException)
            {
                logger.LogDebug("Room {RoomId} requested via gRPC was not found and is skipped", id);
            }
        }
        return reply;
    }

    private static BookingReply ToReply(BookingDto b)
    {
        var reply = new BookingReply
        {
            Id = b.Id, BookingNumber = b.BookingNumber, GuestId = b.GuestId,
            CheckInDate = Utc(b.CheckInDate), CheckOutDate = Utc(b.CheckOutDate), Nights = b.Nights,
            Status = b.Status, TotalAmount = Money(b.TotalAmount), PaidAmount = Money(b.PaidAmount),
            AmountDue = Money(b.AmountDue), Currency = b.Currency, CreatedAt = Utc(b.CreatedAt)
        };
        reply.Rooms.AddRange(b.Rooms.Select(r => new BookingRoomReply
        {
            RoomId = r.RoomId, HotelName = r.HotelName, RoomNumber = r.RoomNumber, RoomTypeName = r.RoomTypeName,
            PricePerNight = Money(r.PricePerNight), Nights = r.Nights, LineTotal = Money(r.LineTotal)
        }));
        return reply;
    }

    /// <summary>Timestamp вимагає UTC; дати з SQL (Kind=Unspecified) трактуються як UTC.</summary>
    private static Timestamp Utc(DateTime value) => Timestamp.FromDateTime(DateTime.SpecifyKind(value, DateTimeKind.Utc));

    private static DecimalValue Money(decimal value)
    {
        var units = decimal.ToInt64(decimal.Truncate(value));
        return new DecimalValue { Units = units, Nanos = decimal.ToInt32((value - units) * 1_000_000_000m) };
    }
}
