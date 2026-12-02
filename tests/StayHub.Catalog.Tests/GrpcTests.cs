using Grpc.Core;
using Grpc.Core.Interceptors;
using StayHub.Tests.Shared;
using Grpc.Net.Client;
using Google.Protobuf;
using StayHub.Catalog.Grpc;

namespace StayHub.Catalog.Tests;

/// <summary>Лаб. 06: gRPC-сервіс Каталогу через TestServer (HTTP/2) — коректні статуси RpcException.</summary>
public class GrpcTests(ApiTests.Factory factory) : IClassFixture<ApiTests.Factory>
{
    // У сервісі згенеровано лише серверну частину (GrpcServices="Server"), тож описуємо методи вручну
    private static Method<TReq, TRes> Unary<TReq, TRes>(string name, MessageParser<TRes> parser)
        where TReq : IMessage<TReq> where TRes : IMessage<TRes>
        => new(MethodType.Unary, "stayhub.catalog.v1.CatalogService", name,
            Marshallers.Create<TReq>(m => m.ToByteArray(), _ => throw new NotSupportedException()),
            Marshallers.Create(m => m.ToByteArray(), parser.ParseFrom));

    private static readonly Method<GetHotelRequest, HotelReply> GetHotel = Unary<GetHotelRequest, HotelReply>("GetHotel", HotelReply.Parser);
    private static readonly Method<GetHotelsByIdsRequest, HotelsReply> GetHotelsByIds =
        Unary<GetHotelsByIdsRequest, HotelsReply>("GetHotelsByIds", HotelsReply.Parser);

    private CallInvoker Invoker(string? token = null)
    {
        var channel = GrpcChannel.ForAddress(factory.Server.BaseAddress,
            new GrpcChannelOptions { HttpHandler = factory.Server.CreateHandler() });
        // Лаб. 09: gRPC-сервіс вимагає products:read — токен у метаданих Authorization (як від Aggregator)
        return channel.CreateCallInvoker().Intercept(metadata =>
        {
            metadata.Add("Authorization", $"Bearer {token ?? TestTokens.Admin()}");
            return metadata;
        });
    }

    [Fact]
    public async Task Call_without_products_read_permission_is_PermissionDenied_and_without_token_Unauthenticated()
    {
        var guestWithoutProducts = TestTokens.Create("no-perms", roles: ["Nobody"]);
        var denied = await Assert.ThrowsAsync<RpcException>(() =>
            Invoker(guestWithoutProducts).AsyncUnaryCall(GetHotel, null, new CallOptions(), new GetHotelRequest { Id = 1 }).ResponseAsync);
        Assert.Equal(StatusCode.PermissionDenied, denied.StatusCode);

        var channel = GrpcChannel.ForAddress(factory.Server.BaseAddress, new GrpcChannelOptions { HttpHandler = factory.Server.CreateHandler() });
        var anonymous = await Assert.ThrowsAsync<RpcException>(() =>
            channel.CreateCallInvoker().AsyncUnaryCall(GetHotel, null, new CallOptions(), new GetHotelRequest { Id = 1 }).ResponseAsync);
        Assert.Equal(StatusCode.Unauthenticated, anonymous.StatusCode);
    }

    [Fact]
    public async Task GetHotel_returns_hotel_with_room_types_and_exact_prices()
    {
        var reply = await Invoker().AsyncUnaryCall(GetHotel, null, new CallOptions(), new GetHotelRequest { Id = 1 });

        Assert.Equal(1, reply.Id);
        Assert.NotEmpty(reply.Name);
        Assert.NotEmpty(reply.RoomTypes);
        Assert.True(reply.RoomTypes[0].BasePrice.Units > 0);
    }

    [Fact]
    public async Task Unknown_id_is_NotFound_and_non_positive_id_is_InvalidArgument()
    {
        var notFound = await Assert.ThrowsAsync<RpcException>(() =>
            Invoker().AsyncUnaryCall(GetHotel, null, new CallOptions(), new GetHotelRequest { Id = 99999 }).ResponseAsync);
        Assert.Equal(StatusCode.NotFound, notFound.StatusCode);

        var invalid = await Assert.ThrowsAsync<RpcException>(() =>
            Invoker().AsyncUnaryCall(GetHotel, null, new CallOptions(), new GetHotelRequest { Id = 0 }).ResponseAsync);
        Assert.Equal(StatusCode.InvalidArgument, invalid.StatusCode);
    }

    [Fact]
    public async Task GetHotelsByIds_skips_missing_ids()
    {
        var request = new GetHotelsByIdsRequest { Ids = { 1, 2, 99999 } };
        var reply = await Invoker().AsyncUnaryCall(GetHotelsByIds, null, new CallOptions(), request);

        Assert.Equal([1, 2], reply.Hotels.Select(h => h.Id).Order().ToArray());
    }
}
