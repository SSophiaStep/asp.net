using System.Data;
using AutoMapper;
using Microsoft.Extensions.Logging;
using StayHub.Bookings.Bll.Abstractions;
using StayHub.Bookings.Bll.Dtos;
using StayHub.Bookings.Dal.Abstractions;
using StayHub.Bookings.Domain.Exceptions;
using StayHub.Bookings.Domain.Models;

namespace StayHub.Bookings.Bll.Services;

/// <summary>
/// Бізнес-логіка агрегату «Бронювання». Єдиний власник бізнес-правил:
/// контролери лише передають сюди дані, SQL живе тільки в DAL.
/// </summary>
public sealed class BookingService(IUnitOfWork uow, IMapper mapper, ILogger<BookingService> logger, ICurrentUser currentUser)
    : IBookingService
{
    public async Task<BookingDto> GetByIdAsync(long id, CancellationToken ct = default)
    {
        var booking = await uow.Bookings.GetWithDetailsAsync(id, ct)
                      ?? throw new NotFoundException($"Booking {id} not found");
        await EnsureOwnerAsync(booking, ct);

        var dto = mapper.Map<BookingDto>(booking);
        dto.PaidAmount = await uow.Payments.GetPaidAmountAsync(id, ct);
        dto.AmountDue = dto.TotalAmount - dto.PaidAmount;
        return dto;
    }

    public async Task<PagedResultDto<BookingSummaryDto>> GetPagedAsync(BookingListQuery query, CancellationToken ct = default)
    {
        if (query.CheckInFrom is not null && query.CheckInTo is not null && query.CheckInTo < query.CheckInFrom)
            throw new ValidationException("checkInTo", "CheckInTo must not be earlier than CheckInFrom");

        // Лаб. 09: claims у бізнес-логіці — користувач без orders:approve бачить лише власні бронювання (гість = його email)
        var guestId = query.GuestId;
        if (!currentUser.CanAccessAllBookings)
        {
            var own = currentUser.Email is null ? null : await uow.Guests.GetByEmailAsync(currentUser.Email, ct);
            if (own is null || (guestId is not null && guestId != own.Id))
                return new PagedResultDto<BookingSummaryDto> { Items = [], Page = query.Page, PageSize = query.PageSize };
            guestId = own.Id;
        }

        var page = await uow.Bookings.GetPagedAsync(guestId, query.Status, query.CheckInFrom, query.CheckInTo,
            query.Page, query.PageSize, ct);

        return new PagedResultDto<BookingSummaryDto>
        {
            Items = mapper.Map<List<BookingSummaryDto>>(page.Items),
            Page = page.Page,
            PageSize = page.PageSize,
            TotalCount = page.TotalCount,
            TotalPages = (int)Math.Ceiling(page.TotalCount / (double)page.PageSize)
        };
    }

    public async Task<IReadOnlyList<BookingStatusChangeDto>> GetHistoryAsync(long id, CancellationToken ct = default)
    {
        var booking = await uow.Bookings.GetByIdAsync(id, ct) ?? throw new NotFoundException($"Booking {id} not found");
        await EnsureOwnerAsync(booking, ct);
        return mapper.Map<List<BookingStatusChangeDto>>(await uow.Bookings.GetHistoryAsync(id, ct));
    }

    /// <summary>
    /// ТРАНЗАКЦІЯ через 2 репозиторії: Guests (ADO.NET) → Bookings (Dapper + usp_Booking_Create).
    /// Якщо номер зайнятий (THROW 50009 у другому репозиторії), гість, створений першим, відкочується.
    /// </summary>
    public async Task<BookingDto> CreateAsync(CreateBookingDto input, CancellationToken ct = default)
    {
        using var activity = Telemetry.Source.StartActivity("Booking.Create");
        activity?.SetTag("booking.rooms_count", input.RoomIds.Count);

        // бізнес-валідація вхідних даних, що стосується кількох полів (DTO — лише дані)
        if ((input.GuestId is null) == (input.Guest is null))
            throw new ValidationException("guestId", "Specify exactly one of GuestId or Guest");
        if (input.CheckOutDate!.Value.Date <= input.CheckInDate!.Value.Date)
            throw new ValidationException("checkOutDate", "CheckOutDate must be later than CheckInDate");
        if (input.RoomIds.Any(id => id <= 0))
            throw new ValidationException("roomIds", "RoomIds must contain positive identifiers");

        var roomIds = input.RoomIds.Distinct().ToList();
        long bookingId;

        await uow.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        try
        {
            // (1) гість: існуючий за Id, або find-or-create за email
            var guestId = await ResolveGuestAsync(input, ct);
            if (!currentUser.CanAccessAllBookings && !await IsOwnGuestAsync(guestId, ct))
                throw new ForbiddenException("Users can create bookings only for themselves (guest email must match the token email)");

            // (2) бізнес-перевірки номерів (для зрозумілих повідомлень; остаточно доступність
            //     перевіряє процедура під UPDLOCK/HOLDLOCK, щоб не було подвійного бронювання)
            var rooms = await uow.Rooms.GetByIdsAsync(roomIds, ct);
            var missing = roomIds.Except(rooms.Select(r => r.Id)).ToList();
            if (missing.Count > 0)
                throw new NotFoundException($"Room(s) {string.Join(", ", missing)} not found");

            var inactive = rooms.Where(r => !r.IsActive).Select(r => r.Id).ToList();
            if (inactive.Count > 0)
                throw new BusinessConflictException($"Room(s) {string.Join(", ", inactive)} are not available for booking");

            var guestsCount = input.AdultsCount + input.ChildrenCount;
            if (rooms.Sum(r => r.Capacity) < guestsCount)
                throw new ValidationException("roomIds",
                    $"Selected rooms fit {rooms.Sum(r => r.Capacity)} guest(s), but {guestsCount} requested");

            // (3) бронювання: процедура робить ЗНІМОК ціни/назви номера і пише історію статусів
            var booking = new Booking
            {
                GuestId = guestId,
                CheckInDate = input.CheckInDate!.Value.Date,
                CheckOutDate = input.CheckOutDate!.Value.Date,
                Details = new BookingDetails
                {
                    AdultsCount = input.AdultsCount,
                    ChildrenCount = input.ChildrenCount,
                    SpecialRequests = input.SpecialRequests,
                    ContactPhone = input.ContactPhone
                },
                // ЗНІМОК (політика дублювання Лаб. 01): назва готелю/номера й ціна беруться з
                // локальної копії Rooms на момент бронювання і більше не оновлюються.
                // Процедура usp_Booking_Create записує той самий знімок у BookingRooms атомарно,
                // під блокуванням, тому ціна не може змінитися між читанням і вставкою.
                Rooms = rooms.Select(r => new BookingRoom
                {
                    RoomId = r.Id,
                    HotelName = r.HotelName,
                    RoomNumber = r.RoomNumber,
                    RoomTypeName = r.RoomTypeName,
                    PricePerNight = r.PricePerNight,
                    Nights = (short)(input.CheckOutDate.Value.Date - input.CheckInDate.Value.Date).Days
                }).ToList()
            };
            bookingId = await uow.Bookings.AddAsync(booking, ct);

            await uow.CommitAsync(ct);
        }
        catch
        {
            await uow.RollbackAsync(ct);    // гість (якщо щойно створений) теж зникає
            throw;
        }

        logger.LogInformation("Booking {BookingId} created for rooms {RoomIds}", bookingId, roomIds);
        return await GetByIdAsync(bookingId, ct);
    }

    public async Task<BookingDto> UpdateAsync(long id, UpdateBookingDto input, string? expectedRowVersion, CancellationToken ct = default)
    {
        var booking = await GetExistingAsync(id, ct);
        await EnsureOwnerAsync(booking, ct);
        if (booking.Status is not (BookingStatus.Pending or BookingStatus.Confirmed))
            throw new BusinessConflictException($"Booking in status {booking.Status} cannot be changed");

        var current = await uow.Bookings.GetWithDetailsAsync(id, ct);
        var guests = input.AdultsCount + input.ChildrenCount;
        var capacity = (await uow.Rooms.GetByIdsAsync(current!.Rooms.Select(r => r.RoomId), ct)).Sum(r => r.Capacity);
        if (capacity > 0 && guests > capacity)
            throw new ValidationException("adultsCount", $"Booked rooms fit {capacity} guest(s), but {guests} requested");

        var details = new BookingDetails
        {
            BookingId = id, AdultsCount = input.AdultsCount, ChildrenCount = input.ChildrenCount,
            EstimatedArrivalTime = input.EstimatedArrivalTime, ContactPhone = input.ContactPhone, SpecialRequests = input.SpecialRequests
        };
        if (!await uow.Bookings.UpdateDetailsAsync(id, details, currentUser.Name, RowVersionToken.Parse(expectedRowVersion), ct))
            throw new ConcurrencyException($"Booking {id} was modified by another request (If-Match mismatch)");

        logger.LogInformation("Booking {BookingId} details updated by {User}", id, currentUser.Name);
        return await GetByIdAsync(id, ct);
    }

    public async Task<BookingDto> ConfirmAsync(long id, string? expectedRowVersion, CancellationToken ct = default)
    {
        var booking = await uow.Bookings.GetWithDetailsAsync(id, ct)
                      ?? throw new NotFoundException($"Booking {id} not found");
        EnsureTransition(booking, BookingStatus.Confirmed);

        // номер могли деактивувати в Каталозі після створення бронювання
        var rooms = await uow.Rooms.GetByIdsAsync(booking.Rooms.Select(r => r.RoomId), ct);
        if (rooms.Any(r => !r.IsActive))
            throw new BusinessConflictException("One or more rooms were deactivated in the catalog; booking cannot be confirmed");

        return await ChangeStatusAsync(id, BookingStatus.Confirmed, null, expectedRowVersion, ct);
    }

    public async Task<BookingDto> CancelAsync(long id, string? reason, string? expectedRowVersion, CancellationToken ct = default)
    {
        var booking = await GetExistingAsync(id, ct);
        EnsureTransition(booking, BookingStatus.Cancelled);
        return await ChangeStatusAsync(id, BookingStatus.Cancelled, reason, expectedRowVersion, ct);
    }

    public async Task<BookingDto> CheckInAsync(long id, string? expectedRowVersion, CancellationToken ct = default)
    {
        var booking = await GetExistingAsync(id, ct);
        EnsureTransition(booking, BookingStatus.CheckedIn);
        return await ChangeStatusAsync(id, BookingStatus.CheckedIn, null, expectedRowVersion, ct);
    }

    public async Task<BookingDto> CheckOutAsync(long id, string? expectedRowVersion, CancellationToken ct = default)
    {
        var booking = await GetExistingAsync(id, ct);
        EnsureTransition(booking, BookingStatus.CheckedOut);
        return await ChangeStatusAsync(id, BookingStatus.CheckedOut, null, expectedRowVersion, ct);
    }

    public async Task DeleteAsync(long id, CancellationToken ct = default)
    {
        var booking = await GetExistingAsync(id, ct);
        if (booking.Status is not (BookingStatus.Cancelled or BookingStatus.CheckedOut))
            throw new BusinessConflictException(
                $"Only Cancelled or CheckedOut booking can be deleted (current: {booking.Status})");

        await uow.Bookings.DeleteAsync(id, ct);
        logger.LogInformation("Booking {BookingId} soft-deleted", id);
    }

    // ------------------------------------------------------------------ helpers

    private async Task<long> ResolveGuestAsync(CreateBookingDto input, CancellationToken ct)
    {
        if (input.GuestId is { } guestId)
        {
            _ = await uow.Guests.GetByIdAsync(guestId, ct) ?? throw new NotFoundException($"Guest {guestId} not found");
            return guestId;
        }

        var existing = await uow.Guests.GetByEmailAsync(input.Guest!.Email, ct);
        if (existing is not null)
        {
            if (existing.IsDeleted)
                throw new BusinessConflictException("Guest account with this email is deactivated");
            return existing.Id;
        }

        var created = await uow.Guests.CreateAsync(mapper.Map<Guest>(input.Guest), ct);
        logger.LogInformation("Guest {GuestId} created within booking transaction", created.Id);
        return created.Id;
    }

    private async Task<Booking> GetExistingAsync(long id, CancellationToken ct)
        => await uow.Bookings.GetByIdAsync(id, ct) ?? throw new NotFoundException($"Booking {id} not found");

    private static void EnsureTransition(Booking booking, string target)
    {
        if (target == BookingStatus.Paid)
            throw new BusinessConflictException("Status Paid is set automatically when the booking is fully paid");

        if (!BookingStatus.CanTransition(booking.Status, target))
            throw new BusinessConflictException(
                $"Invalid status transition: {booking.Status} -> {target} (booking {booking.Id})");
    }

    private async Task<BookingDto> ChangeStatusAsync(long id, string target, string? reason, string? expectedRowVersion,
        CancellationToken ct)
    {
        using var activity = Telemetry.Source.StartActivity("Booking.ChangeStatus");
        activity?.SetTag("booking.id", id);
        activity?.SetTag("booking.target_status", target);

        // процедура usp_Booking_ChangeStatus ще раз перевіряє перехід і RowVersion в явній транзакції
        await uow.Bookings.ChangeStatusAsync(id, target, currentUser.Name, reason, RowVersionToken.Parse(expectedRowVersion), ct);
        logger.LogInformation("Booking {BookingId} status changed to {Status}", id, target);
        return await GetByIdAsync(id, ct);
    }

    // ---------- Лаб. 09: власник бронювання = гість з email із токена (claim email)
    private async Task EnsureOwnerAsync(Booking booking, CancellationToken ct)
    {
        if (currentUser.CanAccessAllBookings) return;
        if (!await IsOwnGuestAsync(booking.GuestId, ct))
            throw new ForbiddenException($"Booking {booking.Id} belongs to another user");
    }

    private async Task<bool> IsOwnGuestAsync(long guestId, CancellationToken ct)
    {
        if (currentUser.Email is null) return false;
        var guest = await uow.Guests.GetByIdAsync(guestId, ct);
        return guest is not null && string.Equals(guest.Email, currentUser.Email, StringComparison.OrdinalIgnoreCase);
    }
}
