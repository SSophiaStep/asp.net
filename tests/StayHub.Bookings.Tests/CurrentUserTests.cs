using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using StayHub.Bookings.Bll.Abstractions;
using StayHub.Bookings.Bll.Dtos;
using StayHub.Bookings.Bll.Services;
using StayHub.Bookings.Domain.Exceptions;
using StayHub.Bookings.Domain.Models;

namespace StayHub.Bookings.Tests;

/// <summary>Лаб. 09: claims користувача в бізнес-логіці — звичайний користувач бачить і змінює лише власні бронювання.</summary>
public class CurrentUserTests
{
    private sealed record FakeUser(string? Email, bool CanAccessAllBookings, string Name = "bob.user") : ICurrentUser
    {
        public string? UserId => "user-1";
    }

    private readonly UowMock _db = new();
    private BookingService Service(ICurrentUser user) => new(_db.Object, TestMapper.Create(), NullLogger<BookingService>.Instance, user);

    public CurrentUserTests()
    {
        _db.Guests.Setup(g => g.GetByIdAsync(10, It.IsAny<CancellationToken>())).ReturnsAsync(new Guest { Id = 10, Email = "bob@stayhub.local" });
        _db.Guests.Setup(g => g.GetByIdAsync(20, It.IsAny<CancellationToken>())).ReturnsAsync(new Guest { Id = 20, Email = "other@stayhub.local" });
        _db.Guests.Setup(g => g.GetByEmailAsync("bob@stayhub.local", It.IsAny<CancellationToken>())).ReturnsAsync(new Guest { Id = 10, Email = "bob@stayhub.local" });
        _db.Bookings.Setup(b => b.GetWithDetailsAsync(1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Booking { Id = 1, GuestId = 10, Status = BookingStatus.Pending, Details = new BookingDetails { AdultsCount = 1 } });
        _db.Bookings.Setup(b => b.GetWithDetailsAsync(2, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Booking { Id = 2, GuestId = 20, Status = BookingStatus.Pending });
        _db.Bookings.Setup(b => b.GetByIdAsync(1, It.IsAny<CancellationToken>())).ReturnsAsync(new Booking { Id = 1, GuestId = 10, Status = BookingStatus.Pending });
        _db.Bookings.Setup(b => b.GetByIdAsync(3, It.IsAny<CancellationToken>())).ReturnsAsync(new Booking { Id = 3, GuestId = 10, Status = BookingStatus.Paid });
        _db.Rooms.Setup(r => r.GetByIdsAsync(It.IsAny<IEnumerable<long>>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);
    }

    [Fact]
    public async Task User_gets_own_booking_but_Forbidden_for_foreign_one()
    {
        var service = Service(new FakeUser("bob@stayhub.local", CanAccessAllBookings: false));

        Assert.Equal(1, (await service.GetByIdAsync(1)).Id);
        await Assert.ThrowsAsync<ForbiddenException>(() => service.GetByIdAsync(2));
    }

    [Fact]
    public async Task Manager_reads_any_booking()
    {
        var booking = await Service(new FakeUser("john@stayhub.local", CanAccessAllBookings: true)).GetByIdAsync(2);
        Assert.Equal(2, booking.Id);
    }

    [Fact]
    public async Task User_list_is_filtered_by_own_guest_id_from_token_email()
    {
        _db.Bookings.Setup(b => b.GetPagedAsync(It.IsAny<long?>(), null, null, null, 1, 20, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PagedResult<Booking>([], 1, 20, 0));

        await Service(new FakeUser("bob@stayhub.local", false)).GetPagedAsync(new BookingListQuery());

        _db.Bookings.Verify(b => b.GetPagedAsync(10, null, null, null, 1, 20, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task User_without_guest_profile_gets_empty_list_without_database_query()
    {
        var page = await Service(new FakeUser("nobody@stayhub.local", false)).GetPagedAsync(new BookingListQuery());

        Assert.Empty(page.Items);
        _db.Bookings.Verify(b => b.GetPagedAsync(It.IsAny<long?>(), It.IsAny<string?>(), It.IsAny<DateTime?>(), It.IsAny<DateTime?>(),
            It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Update_writes_audit_user_from_claims_and_rejects_paid_booking()
    {
        _db.Bookings.Setup(b => b.UpdateDetailsAsync(1, It.IsAny<BookingDetails>(), "bob.user", null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        var service = Service(new FakeUser("bob@stayhub.local", false));

        await service.UpdateAsync(1, new UpdateBookingDto { AdultsCount = 2, SpecialRequests = "Late check-in" }, null);
        _db.Bookings.Verify(b => b.UpdateDetailsAsync(1, It.Is<BookingDetails>(d => d.AdultsCount == 2 && d.SpecialRequests == "Late check-in"),
            "bob.user", null, It.IsAny<CancellationToken>()), Times.Once);

        await Assert.ThrowsAsync<BusinessConflictException>(() => service.UpdateAsync(3, new UpdateBookingDto(), null));
    }

    [Fact]
    public async Task Update_with_stale_row_version_is_concurrency_conflict()
    {
        _db.Bookings.Setup(b => b.UpdateDetailsAsync(1, It.IsAny<BookingDetails>(), It.IsAny<string?>(), It.IsAny<byte[]?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        await Assert.ThrowsAsync<ConcurrencyException>(() =>
            Service(new SystemCurrentUser()).UpdateAsync(1, new UpdateBookingDto(), "AAAAAAAAB9E="));
    }
}
