using StayHub.Security;
using Grpc.Core;
using StayHub.Catalog.Bll.Abstractions;
using StayHub.Catalog.Bll.Dtos;
using StayHub.Catalog.Domain.Exceptions;
using StayHub.Catalog.Grpc;

namespace StayHub.Catalog.Api.Grpc;

/// <summary>
/// gRPC-адаптер над BLL (як контролер для REST): той самий IHotelService з дворівневим кешем,
/// тож кешування працює для обох протоколів без дублювання коду.
/// Доменні винятки → RpcException з точним кодом (NotFound, InvalidArgument), а не Internal.
/// </summary>
[RequirePermission(Permissions.ProductsRead)]                       // Лаб. 09: Aggregator — токен Client Credentials (products.read)
public sealed class CatalogGrpcService(IHotelService hotels, ILogger<CatalogGrpcService> logger)
    : CatalogService.CatalogServiceBase
{
    public const int MaxIdsPerRequest = 50;

    public override async Task<HotelReply> GetHotel(GetHotelRequest request, ServerCallContext context)
    {
        if (request.Id <= 0)
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Id must be positive"));

        try
        {
            return ToReply(await hotels.GetByIdAsync(request.Id, context.CancellationToken));
        }
        catch (EntityNotFoundException ex)
        {
            throw new RpcException(new Status(StatusCode.NotFound, ex.Message));
        }
    }

    public override async Task<HotelsReply> GetHotelsByIds(GetHotelsByIdsRequest request, ServerCallContext context)
    {
        if (request.Ids.Count is 0 or > MaxIdsPerRequest)
            throw new RpcException(new Status(StatusCode.InvalidArgument, $"Provide 1..{MaxIdsPerRequest} ids"));
        if (request.Ids.Any(id => id <= 0))
            throw new RpcException(new Status(StatusCode.InvalidArgument, "All ids must be positive"));

        var reply = new HotelsReply();
        foreach (var id in request.Ids.Distinct())                               // DbContext не потокобезпечний → послідовно
        {
            try
            {
                reply.Hotels.Add(ToReply(await hotels.GetByIdAsync(id, context.CancellationToken)));
            }
            catch (EntityNotFoundException)
            {
                logger.LogDebug("Hotel {HotelId} requested via gRPC was not found and is skipped", id);
            }
        }
        return reply;
    }

    private static HotelReply ToReply(HotelDetailsDto h)
    {
        var reply = new HotelReply
        {
            Id = h.Id, Name = h.Name, Slug = h.Slug, City = h.City, Address = h.Address,
            StarRating = h.StarRating, IsPublished = h.IsPublished
        };
        reply.RoomTypes.AddRange(h.RoomTypes.Select(rt => new RoomTypeReply
        {
            Id = rt.Id, Name = rt.Name, Capacity = rt.Capacity, BasePrice = ToDecimalValue(rt.BasePrice), BedType = rt.BedType
        }));
        return reply;
    }

    /// <summary>decimal → units + nanos без втрати точності.</summary>
    internal static DecimalValue ToDecimalValue(decimal value)
    {
        var units = decimal.ToInt64(decimal.Truncate(value));
        var nanos = decimal.ToInt32((value - units) * 1_000_000_000m);
        return new DecimalValue { Units = units, Nanos = nanos };
    }
}
