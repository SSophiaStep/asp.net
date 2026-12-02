using StayHub.Bookings.Bll.Dtos;
using StayHub.Bookings.Domain.Models;

namespace StayHub.Bookings.Tests;

public class MappingTests
{
    [Fact]
    public void AutoMapper_configuration_is_valid()
        => TestMapper.Configuration.AssertConfigurationIsValid();

    [Fact]
    public void Booking_maps_to_dto_with_snapshot_rooms_and_base64_rowversion()
    {
        var booking = new Booking
        {
            Id = 7,
            BookingNumber = "BK-1",
            CheckInDate = new DateTime(2027, 1, 10),
            CheckOutDate = new DateTime(2027, 1, 13),
            Status = BookingStatus.Pending,
            TotalAmount = 5400,
            RowVersion = [0, 0, 0, 0, 0, 0, 7, 210],
            Details = new BookingDetails { AdultsCount = 2 },
            Rooms = [new BookingRoom { RoomId = 101, HotelName = "Hotel", PricePerNight = 1800, Nights = 3, LineTotal = 5400 }]
        };

        var dto = TestMapper.Create().Map<BookingDto>(booking);

        Assert.Equal(3, dto.Nights);
        Assert.Equal("AAAAAAAAB9I=", dto.RowVersion);
        Assert.Equal(2, dto.Details!.AdultsCount);
        Assert.Equal(1800, Assert.Single(dto.Rooms).PricePerNight);
    }
}
