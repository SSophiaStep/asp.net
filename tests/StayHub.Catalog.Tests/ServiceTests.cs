using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using StayHub.Catalog.Bll.Dtos;
using StayHub.Catalog.Bll.Services;
using StayHub.Catalog.Dal;
using StayHub.Catalog.Domain.Exceptions;

namespace StayHub.Catalog.Tests;

/// <summary>BLL через справжні репозиторії/UoW над InMemory-базою.</summary>
public class ServiceTests
{
    private static CreateHotelDto NewHotel(string slug) => new()
    {
        Name = "Test Hotel", Slug = slug, City = "Київ", Address = "вул. Тестова, 1", StarRating = 3
    };

    [Fact]
    public async Task Create_hotel_then_duplicate_slug_throws_Conflict()
    {
        await using var db = await TestDb.CreateSeededAsync();
        var service = new HotelService(new UnitOfWork(db), TestDb.Mapper, NullLogger<HotelService>.Instance);

        var created = await service.CreateAsync(NewHotel("test-hotel"));

        Assert.True(created.Id > 0);
        await Assert.ThrowsAsync<ConflictException>(() => service.CreateAsync(NewHotel("test-hotel")));
    }

    [Fact]
    public async Task Get_unknown_hotel_throws_EntityNotFound()
    {
        await using var db = await TestDb.CreateSeededAsync();
        var service = new HotelService(new UnitOfWork(db), TestDb.Mapper, NullLogger<HotelService>.Instance);

        await Assert.ThrowsAsync<EntityNotFoundException>(() => service.GetByIdAsync(999_999));
    }

    [Fact]
    public async Task Change_price_is_persisted_with_one_SaveChanges()
    {
        await using var db = await TestDb.CreateSeededAsync();
        var id = await db.RoomTypes.Where(rt => rt.Name == "Deluxe").Select(rt => rt.Id).SingleAsync();
        var service = new RoomTypeService(new UnitOfWork(db), TestDb.Mapper, NullLogger<RoomTypeService>.Instance);

        var dto = await service.ChangePriceAsync(id, new ChangePriceDto { NewPrice = 3100m });

        Assert.Equal(3100m, dto.BasePrice);
        db.ChangeTracker.Clear();
        Assert.Equal(3100m, (await db.RoomTypes.SingleAsync(rt => rt.Id == id)).BasePrice);
    }

    [Fact]
    public async Task Room_number_already_used_in_hotel_throws_Conflict()
    {
        await using var db = await TestDb.CreateSeededAsync();
        var deluxeId = await db.RoomTypes.Where(rt => rt.Name == "Deluxe").Select(rt => rt.Id).SingleAsync();
        var service = new RoomTypeService(new UnitOfWork(db), TestDb.Mapper, NullLogger<RoomTypeService>.Instance);

        // номер 101 уже є в Standard Double того самого готелю «Буковина»
        await Assert.ThrowsAsync<ConflictException>(() =>
            service.AddRoomAsync(deluxeId, new CreateRoomDto { RoomNumber = "101", Floor = 1 }));
    }

    [Fact]
    public async Task Adding_same_amenity_twice_throws_DomainException()
    {
        await using var db = await TestDb.CreateSeededAsync();
        var deluxeId = await db.RoomTypes.Where(rt => rt.Name == "Deluxe").Select(rt => rt.Id).SingleAsync();
        var service = new RoomTypeService(new UnitOfWork(db), TestDb.Mapper, NullLogger<RoomTypeService>.Instance);

        await service.AddAmenityAsync(deluxeId, new AddAmenityDto { AmenityId = 8, IsComplimentary = true });
        await Assert.ThrowsAsync<DomainException>(() =>
            service.AddAmenityAsync(deluxeId, new AddAmenityDto { AmenityId = 8, IsComplimentary = true }));
    }
}
