using StayHub.Catalog.Domain.Entities;
using StayHub.Catalog.Domain.Exceptions;

namespace StayHub.Catalog.Tests;

/// <summary>Бізнес-правила сутностей (без БД).</summary>
public class DomainTests
{
    private static Hotel NewHotel() => new("Test", "test-hotel", "Київ", "вул. Тестова, 1", 3);

    [Theory]
    [InlineData(0)]
    [InlineData(-10)]
    public void RoomType_requires_positive_price(int price)
        => Assert.Throws<DomainException>(() => NewHotel().AddRoomType("Std", 2, price, null, "Double"));

    [Fact]
    public void ChangePrice_rejects_non_positive_and_keeps_old_value()
    {
        var roomType = NewHotel().AddRoomType("Std", 2, 1000m, null, "Double");

        Assert.Throws<DomainException>(() => roomType.ChangePrice(0));
        Assert.Equal(1000m, roomType.BasePrice);

        roomType.ChangePrice(1250.50m);
        Assert.Equal(1250.50m, roomType.BasePrice);
    }

    [Fact]
    public void Duplicate_room_type_name_in_hotel_is_rejected()
    {
        var hotel = NewHotel();
        hotel.AddRoomType("Deluxe", 2, 1000m, null, "King");
        Assert.Throws<DomainException>(() => hotel.AddRoomType("deluxe", 3, 2000m, null, "King"));
    }

    [Fact]
    public void Paid_amenity_requires_extra_charge_and_duplicates_are_rejected()
    {
        var roomType = NewHotel().AddRoomType("Std", 2, 1000m, null, "Double");
        var sauna = new Amenity(6, "sauna", "Сауна", "Wellness");

        Assert.Throws<DomainException>(() => roomType.AddAmenity(sauna, isComplimentary: false, extraCharge: null));
        Assert.Throws<DomainException>(() => roomType.AddAmenity(sauna, isComplimentary: true, extraCharge: 100));

        roomType.AddAmenity(sauna, isComplimentary: false, extraCharge: 800);
        Assert.Throws<DomainException>(() => roomType.AddAmenity(sauna, true, null));
    }

    [Fact]
    public void Room_cannot_be_deactivated_twice()
    {
        var room = NewHotel().AddRoomType("Std", 2, 1000m, null, "Double").AddRoom("101", 1);
        room.Deactivate();
        Assert.Throws<DomainException>(() => room.Deactivate());
    }

    [Theory]
    [InlineData("Lviv Inn")]
    [InlineData("lviv--inn")]
    [InlineData("")]
    public void Invalid_slug_is_rejected(string slug)
        => Assert.Throws<DomainException>(() => new Hotel("Name", slug, "Львів", "Ринок, 1", 4));
}
