using System.Data;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using StayHub.Bookings.Bll.Abstractions;
using StayHub.Bookings.Bll.Dtos;
using StayHub.Bookings.Bll.Services;
using StayHub.Bookings.Domain.Exceptions;
using StayHub.Bookings.Domain.Models;

namespace StayHub.Bookings.Tests;

/// <summary>Unit-тести BLL: DAL/UoW замокано, перевіряються бізнес-правила й керування транзакцією.</summary>
public class BookingServiceTests
{
    private readonly UowMock _db = new();
    private readonly BookingService _service;

    public BookingServiceTests()
        => _service = new BookingService(_db.Object, TestMapper.Create(), NullLogger<BookingService>.Instance, new SystemCurrentUser());

    private static Room ActiveRoom(long id, byte capacity = 2) => new()
    {
        Id = id, HotelId = 1, HotelName = "Hotel", RoomNumber = id.ToString(), RoomTypeName = "Std",
        Capacity = capacity, PricePerNight = 1000, IsActive = true
    };

    private static CreateBookingDto NewGuestBooking(params long[] roomIds) => new()
    {
        Guest = new CreateGuestDto { Email = "sean.obrien@example.com", FullName = "Sean O'Brien", Country = "IE" },
        CheckInDate = new DateTime(2027, 3, 1),
        CheckOutDate = new DateTime(2027, 3, 4),
        RoomIds = roomIds.ToList(),
        AdultsCount = 2
    };

    [Fact]
    public async Task Confirm_nonexistent_booking_throws_NotFound()
    {
        _db.Bookings.Setup(r => r.GetWithDetailsAsync(42, It.IsAny<CancellationToken>())).ReturnsAsync((Booking?)null);

        await Assert.ThrowsAsync<NotFoundException>(() => _service.ConfirmAsync(42, null));

        _db.Bookings.Verify(r => r.ChangeStatusAsync(It.IsAny<long>(), It.IsAny<string>(), It.IsAny<string?>(),
            It.IsAny<string?>(), It.IsAny<byte[]?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Confirm_already_confirmed_booking_throws_BusinessConflict()
    {
        _db.Bookings.Setup(r => r.GetWithDetailsAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Booking { Id = 1, Status = BookingStatus.Confirmed });

        var ex = await Assert.ThrowsAsync<BusinessConflictException>(() => _service.ConfirmAsync(1, null));

        Assert.Contains("Confirmed -> Confirmed", ex.Message);
    }

    [Fact]
    public async Task CheckIn_unpaid_booking_throws_BusinessConflict()
    {
        _db.Bookings.Setup(r => r.GetByIdAsync(3, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Booking { Id = 3, Status = BookingStatus.Confirmed });

        await Assert.ThrowsAsync<BusinessConflictException>(() => _service.CheckInAsync(3, null));
    }

    [Fact]
    public async Task Create_commits_when_guest_and_booking_succeed()
    {
        _db.Guests.Setup(r => r.GetByEmailAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync((Guest?)null);
        _db.Guests.Setup(r => r.CreateAsync(It.IsAny<Guest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Guest { Id = 10, FullName = "Sean O'Brien" });
        _db.Rooms.Setup(r => r.GetByIdsAsync(It.IsAny<IEnumerable<long>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([ActiveRoom(302)]);
        _db.Bookings.Setup(r => r.AddAsync(It.IsAny<Booking>(), It.IsAny<CancellationToken>())).ReturnsAsync(55);
        _db.Bookings.Setup(r => r.GetWithDetailsAsync(55, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Booking { Id = 55, GuestId = 10, TotalAmount = 3000 });

        var result = await _service.CreateAsync(NewGuestBooking(302));

        Assert.Equal(55, result.Id);
        _db.Bookings.Verify(r => r.AddAsync(It.Is<Booking>(b => b.GuestId == 10 && b.Rooms.Single().RoomId == 302),
            It.IsAny<CancellationToken>()), Times.Once);
        _db.Uow.Verify(u => u.BeginTransactionAsync(IsolationLevel.ReadCommitted, It.IsAny<CancellationToken>()), Times.Once);
        _db.Uow.Verify(u => u.CommitAsync(It.IsAny<CancellationToken>()), Times.Once);
        _db.Uow.Verify(u => u.RollbackAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Create_rolls_back_guest_when_second_repository_fails()
    {
        // (1) перший репозиторій створює гостя, (2) другий — падає: номер зайнятий (THROW 50009)
        _db.Guests.Setup(r => r.GetByEmailAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync((Guest?)null);
        _db.Guests.Setup(r => r.CreateAsync(It.IsAny<Guest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Guest { Id = 10 });
        _db.Rooms.Setup(r => r.GetByIdsAsync(It.IsAny<IEnumerable<long>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([ActiveRoom(101)]);
        _db.Bookings.Setup(r => r.AddAsync(It.IsAny<Booking>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new BusinessConflictException("One or more rooms are not available for the selected dates"));

        await Assert.ThrowsAsync<BusinessConflictException>(() => _service.CreateAsync(NewGuestBooking(101)));

        _db.Guests.Verify(r => r.CreateAsync(It.IsAny<Guest>(), It.IsAny<CancellationToken>()), Times.Once);
        _db.Uow.Verify(u => u.RollbackAsync(It.IsAny<CancellationToken>()), Times.Once);
        _db.Uow.Verify(u => u.CommitAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Create_with_unknown_room_throws_NotFound_and_rolls_back()
    {
        _db.Guests.Setup(r => r.GetByIdAsync(1, It.IsAny<CancellationToken>())).ReturnsAsync(new Guest { Id = 1 });
        _db.Rooms.Setup(r => r.GetByIdsAsync(It.IsAny<IEnumerable<long>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        var input = NewGuestBooking(999);
        input.Guest = null;
        input.GuestId = 1;

        await Assert.ThrowsAsync<NotFoundException>(() => _service.CreateAsync(input));
        _db.Uow.Verify(u => u.RollbackAsync(It.IsAny<CancellationToken>()), Times.Once);
        _db.Bookings.Verify(r => r.AddAsync(It.IsAny<Booking>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Create_with_insufficient_capacity_throws_Validation()
    {
        _db.Guests.Setup(r => r.GetByIdAsync(1, It.IsAny<CancellationToken>())).ReturnsAsync(new Guest { Id = 1 });
        _db.Rooms.Setup(r => r.GetByIdsAsync(It.IsAny<IEnumerable<long>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([ActiveRoom(101, capacity: 2)]);

        var input = NewGuestBooking(101);
        input.Guest = null;
        input.GuestId = 1;
        input.AdultsCount = 3;

        await Assert.ThrowsAsync<ValidationException>(() => _service.CreateAsync(input));
    }

    [Fact]
    public async Task Delete_active_booking_throws_BusinessConflict()
    {
        _db.Bookings.Setup(r => r.GetByIdAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Booking { Id = 1, Status = BookingStatus.Paid });

        await Assert.ThrowsAsync<BusinessConflictException>(() => _service.DeleteAsync(1));
        _db.Bookings.Verify(r => r.DeleteAsync(It.IsAny<long>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Create_with_both_guest_and_guestId_throws_Validation_before_transaction()
    {
        var input = NewGuestBooking(302);
        input.GuestId = 1;

        await Assert.ThrowsAsync<ValidationException>(() => _service.CreateAsync(input));
        _db.Uow.Verify(u => u.BeginTransactionAsync(It.IsAny<IsolationLevel>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Create_with_checkout_before_checkin_throws_Validation()
    {
        var input = NewGuestBooking(302);
        input.CheckOutDate = input.CheckInDate!.Value.AddDays(-1);

        await Assert.ThrowsAsync<ValidationException>(() => _service.CreateAsync(input));
    }
}
