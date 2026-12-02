using AutoMapper;
using Microsoft.Extensions.Logging;
using StayHub.Bookings.Bll.Abstractions;
using StayHub.Bookings.Bll.Dtos;
using StayHub.Bookings.Dal.Abstractions;
using StayHub.Bookings.Domain.Exceptions;
using StayHub.Bookings.Domain.Models;

namespace StayHub.Bookings.Bll.Services;

public sealed class RoomService(IUnitOfWork uow, IMapper mapper, ILogger<RoomService> logger) : IRoomService
{
    public async Task<IReadOnlyList<RoomDto>> GetAllAsync(CancellationToken ct = default)
        => mapper.Map<List<RoomDto>>(await uow.Rooms.GetAllAsync(ct));

    public async Task<RoomDto> GetByIdAsync(long id, CancellationToken ct = default)
    {
        var room = await uow.Rooms.GetByIdAsync(id, ct) ?? throw new NotFoundException($"Room {id} not found");
        return mapper.Map<RoomDto>(room);
    }

    public async Task<IReadOnlyList<RoomDto>> GetAvailableAsync(RoomAvailabilityQuery query, CancellationToken ct = default)
    {
        var checkIn = query.CheckIn!.Value.Date;
        var checkOut = query.CheckOut!.Value.Date;
        if (checkOut <= checkIn)
            throw new ValidationException("checkOut", "CheckOut must be later than CheckIn");

        var rooms = await uow.Rooms.GetAvailableAsync(checkIn, checkOut, query.Guests, query.HotelId, ct);
        return mapper.Map<List<RoomDto>>(rooms);
    }

    public async Task<(RoomDto Room, bool Created)> UpsertAsync(UpsertRoomDto input, CancellationToken ct = default)
    {
        var existed = await uow.Rooms.GetByIdAsync(input.Id, ct) is not null;
        await uow.Rooms.UpsertAsync(mapper.Map<Room>(input), ct);
        logger.LogInformation("Room copy {RoomId} {Action} from Catalog", input.Id, existed ? "updated" : "created");

        var saved = await uow.Rooms.GetByIdAsync(input.Id, ct)
                    ?? throw new InvalidOperationException($"Room {input.Id} was not saved");
        return (mapper.Map<RoomDto>(saved), !existed);
    }

    public async Task DeactivateAsync(long id, CancellationToken ct = default)
    {
        if (await uow.Rooms.GetByIdAsync(id, ct) is null)
            throw new NotFoundException($"Room {id} not found");

        await uow.Rooms.DeleteAsync(id, ct);
        logger.LogInformation("Room copy {RoomId} deactivated", id);
    }
}
