using AutoMapper;
using Microsoft.Extensions.Logging;
using StayHub.Catalog.Bll.Abstractions;
using StayHub.Catalog.Bll.Dtos;
using StayHub.Catalog.Bll.Specifications;
using StayHub.Catalog.Dal.Abstractions;
using StayHub.Catalog.Domain.Entities;
using StayHub.Catalog.Domain.Exceptions;

namespace StayHub.Catalog.Bll.Services;

public sealed class RoomTypeService(IUnitOfWork uow, IMapper mapper, ILogger<RoomTypeService> logger) : IRoomTypeService
{
    public async Task<PagedResult<RoomTypeDto>> GetListAsync(RoomTypeQuery query, CancellationToken ct = default)
    {
        var page = Math.Max(query.Page, 1);
        var pageSize = Math.Clamp(query.PageSize, 1, HotelService.MaxPageSize);
        query.Page = page;

        var spec = new RoomTypesFilterSpec(query, pageSize);              // друга специфікація, той самий репозиторій
        var items = await uow.RoomTypes.ListAsync(spec, ct);
        var total = await uow.RoomTypes.CountAsync(spec, ct);

        return new PagedResult<RoomTypeDto>(mapper.Map<List<RoomTypeDto>>(items), total, page, pageSize);
    }

    public async Task<RoomTypeDto> GetByIdAsync(int id, CancellationToken ct = default)
    {
        var roomType = await uow.RoomTypes.GetWithAmenitiesAsync(id, ct)  // explicit loading: два запити
                       ?? throw EntityNotFoundException.For<RoomType>(id);
        return mapper.Map<RoomTypeDto>(roomType);
    }

    public async Task<RoomTypeDto> CreateAsync(int hotelId, CreateRoomTypeDto input, CancellationToken ct = default)
    {
        var hotel = await uow.Hotels.GetWithDetailsAsync(hotelId, asTracking: true, ct)
                    ?? throw EntityNotFoundException.For<Hotel>(hotelId);

        // унікальність назви в межах готелю і ціна > 0 перевіряє сама сутність (DomainException → 409)
        var roomType = hotel.AddRoomType(input.Name, input.Capacity, input.BasePrice, input.AreaSqm, input.BedType);
        await uow.SaveChangesAsync(ct);

        logger.LogInformation("Room type {RoomTypeId} created in hotel {HotelId}", roomType.Id, hotelId);
        return mapper.Map<RoomTypeDto>(roomType);
    }

    public async Task<RoomTypeDto> ChangePriceAsync(int id, ChangePriceDto input, CancellationToken ct = default)
    {
        using var activity = Telemetry.Source.StartActivity("RoomType.ChangePrice");
        activity?.SetTag("room_type.id", id);

        var roomType = await uow.RoomTypes.GetWithAmenitiesAsync(id, ct)
                       ?? throw EntityNotFoundException.For<RoomType>(id);

        var oldPrice = roomType.BasePrice;
        roomType.ChangePrice(input.NewPrice);                             // інваріант ціни — у сутності
        await uow.SaveChangesAsync(ct);

        // Подія RoomPriceChanged оновить копію ціни в сервісі Booking (Лаб. 08);
        // вже створені бронювання зберігають ЗНІМОК старої ціни.
        logger.LogInformation("Room type {RoomTypeId} price changed {OldPrice} -> {NewPrice}", id, oldPrice, input.NewPrice);
        return mapper.Map<RoomTypeDto>(roomType);
    }

    public async Task<RoomTypeDto> AddAmenityAsync(int id, AddAmenityDto input, CancellationToken ct = default)
    {
        var roomType = await uow.RoomTypes.GetWithAmenitiesAsync(id, ct)
                       ?? throw EntityNotFoundException.For<RoomType>(id);
        var amenity = await uow.Amenities.GetByIdAsync(input.AmenityId, ct)
                      ?? throw EntityNotFoundException.For<Amenity>(input.AmenityId);

        roomType.AddAmenity(amenity, input.IsComplimentary, input.ExtraCharge);   // дубль → DomainException → 409
        await uow.SaveChangesAsync(ct);

        logger.LogInformation("Amenity {AmenityCode} added to room type {RoomTypeId}", amenity.Code, id);
        return mapper.Map<RoomTypeDto>(roomType);
    }

    public async Task RemoveAmenityAsync(int id, int amenityId, CancellationToken ct = default)
    {
        var roomType = await uow.RoomTypes.GetWithAmenitiesAsync(id, ct)
                       ?? throw EntityNotFoundException.For<RoomType>(id);
        if (roomType.RoomTypeAmenities.All(a => a.AmenityId != amenityId))
            throw new EntityNotFoundException($"Amenity {amenityId} is not assigned to room type {id}");

        roomType.RemoveAmenity(amenityId);
        await uow.SaveChangesAsync(ct);
        logger.LogInformation("Amenity {AmenityId} removed from room type {RoomTypeId}", amenityId, id);
    }

    public async Task<RoomDto> AddRoomAsync(int id, CreateRoomDto input, CancellationToken ct = default)
    {
        var roomType = await uow.RoomTypes.GetWithRoomsAsync(id, ct)       // номери довантажуються лише тут
                       ?? throw EntityNotFoundException.For<RoomType>(id);

        if (await uow.RoomTypes.RoomNumberExistsInHotelAsync(roomType.HotelId, input.RoomNumber.Trim(), ct))
            throw new ConflictException($"Room {input.RoomNumber} already exists in hotel {roomType.HotelId}");

        var room = roomType.AddRoom(input.RoomNumber, input.Floor);
        await uow.SaveChangesAsync(ct);

        logger.LogInformation("Room {RoomId} ({RoomNumber}) added to room type {RoomTypeId}", room.Id, room.RoomNumber, id);
        return mapper.Map<RoomDto>(room);
    }

    public async Task SetRoomActiveAsync(int id, int roomId, bool active, CancellationToken ct = default)
    {
        var roomType = await uow.RoomTypes.GetWithRoomsAsync(id, ct)
                       ?? throw EntityNotFoundException.For<RoomType>(id);
        var room = roomType.Rooms.FirstOrDefault(r => r.Id == roomId)
                   ?? throw new EntityNotFoundException($"Room {roomId} not found in room type {id}");

        if (active) room.Activate(); else room.Deactivate();             // повторна дія → DomainException → 409
        await uow.SaveChangesAsync(ct);
        logger.LogInformation("Room {RoomId} active={Active}", roomId, active);
    }
}
