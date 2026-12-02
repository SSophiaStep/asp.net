using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using StayHub.Catalog.Bll.Dtos;
using StayHub.Catalog.Bll.Specifications;
using StayHub.Catalog.Dal;
using StayHub.Catalog.Dal.Seeding;

namespace StayHub.Catalog.Tests;

/// <summary>Репозиторії (eager / explicit / LINQ M:N), специфікації, сідінг — на InMemory-базі.</summary>
public class RepositoryAndSpecificationTests
{
    [Fact]
    public async Task Seeding_is_idempotent()
    {
        await using var db = await TestDb.CreateSeededAsync();
        var hotels = await db.Hotels.CountAsync();
        var roomTypes = await db.RoomTypes.CountAsync();

        await DbInitializer.SeedAsync(db, NullLogger.Instance);         // повторний запуск

        Assert.Equal(12, hotels);
        Assert.Equal(hotels, await db.Hotels.CountAsync());
        Assert.Equal(roomTypes, await db.RoomTypes.CountAsync());
        Assert.Equal(8, await db.Amenities.CountAsync());                // HasData
    }

    [Fact]
    public async Task Page_2_returns_total_count_of_all_records()
    {
        await using var db = await TestDb.CreateSeededAsync();
        var uow = new UnitOfWork(db);
        var spec = new HotelsFilterSpec(new HotelQuery { Page = 2, PageSize = 5 }, pageSize: 5);

        var items = await uow.Hotels.ListAsync(spec);
        var total = await uow.Hotels.CountAsync(spec);

        Assert.Equal(5, items.Count);
        Assert.Equal(12, total);                                         // усі записи, а не лише сторінка
    }

    [Fact]
    public async Task Hotel_filter_and_sort_are_applied()
    {
        await using var db = await TestDb.CreateSeededAsync();
        var uow = new UnitOfWork(db);
        var spec = new HotelsFilterSpec(new HotelQuery { MinStars = 4, SortBy = "stars", SortDir = "desc" }, 20);

        var items = await uow.Hotels.ListAsync(spec);

        Assert.All(items, h => Assert.True(h.StarRating >= 4));
        Assert.Equal(5, items[0].StarRating);                            // Hotel Kyiv Center — 5*
        Assert.Equal(items.Count, await uow.Hotels.CountAsync(spec));
    }

    [Fact]
    public async Task Second_specification_filters_by_amenity_through_join_entity()
    {
        await using var db = await TestDb.CreateSeededAsync();
        var uow = new UnitOfWork(db);
        var spec = new RoomTypesFilterSpec(new RoomTypeQuery { Amenity = "sauna", SortBy = "price" }, 20);

        var items = await uow.RoomTypes.ListAsync(spec);

        var only = Assert.Single(items);
        Assert.Equal("Family Chalet", only.Name);
        Assert.Equal("Карпатські Зорі", only.Hotel.Name);                // Include з тієї самої специфікації
    }

    [Fact]
    public async Task Eager_loading_returns_full_hotel_graph()
    {
        await using var db = await TestDb.CreateSeededAsync();
        var uow = new UnitOfWork(db);
        var id = await db.Hotels.Where(h => h.Slug == "bukovyna-chernivtsi").Select(h => h.Id).SingleAsync();

        var hotel = await uow.Hotels.GetWithDetailsAsync(id);

        Assert.NotNull(hotel!.Detail);
        Assert.Equal(2, hotel.RoomTypes.Count);
        Assert.Equal(3, hotel.RoomTypes.Sum(rt => rt.Rooms.Count));
        Assert.All(hotel.RoomTypes.SelectMany(rt => rt.RoomTypeAmenities), a => Assert.NotNull(a.Amenity));
    }

    [Fact]
    public async Task Explicit_loading_loads_amenities_only_when_requested()
    {
        await using var db = await TestDb.CreateSeededAsync();
        var uow = new UnitOfWork(db);
        var id = await db.RoomTypes.Where(rt => rt.Name == "Deluxe").Select(rt => rt.Id).SingleAsync();

        var withAmenities = await uow.RoomTypes.GetWithAmenitiesAsync(id);

        Assert.Equal(6, withAmenities!.RoomTypeAmenities.Count);
        Assert.Empty(withAmenities.Rooms);                               // номери не запитувались — не завантажені
    }

    [Fact]
    public async Task Linq_many_to_many_query_uses_AddedAt_of_join_entity()
    {
        await using var db = await TestDb.CreateSeededAsync();
        var uow = new UnitOfWork(db);

        var recent = await uow.RoomTypeAmenities.GetRecentlyAddedAsync("wifi", DateTime.UtcNow.AddDays(-1));
        var usage = await uow.RoomTypeAmenities.GetUsageAsync();

        Assert.Equal(14, recent.Count);                                  // 5 типів з Лаб. 01 + 9 додаткових
        Assert.True(recent.Zip(recent.Skip(1)).All(p => p.First.AddedAt >= p.Second.AddedAt));
        Assert.Equal(14, usage.Single(u => u.Code == "wifi").RoomTypesCount);
        Assert.Empty(await uow.RoomTypeAmenities.GetRecentlyAddedAsync("wifi", DateTime.UtcNow.AddDays(1)));
    }

    [Fact]
    public void AutoMapper_configuration_is_valid()
        => TestDb.MapperConfiguration.AssertConfigurationIsValid();
}
