using StayHub.Bookings.Bll.Dtos;

namespace StayHub.Bookings.Bll.Abstractions;

public interface IGuestService
{
    Task<GuestDto> GetByIdAsync(long id, CancellationToken ct = default);
    Task<PagedResultDto<GuestDto>> SearchAsync(string? search, int page, int pageSize, CancellationToken ct = default);
    Task<GuestDto> CreateAsync(CreateGuestDto input, CancellationToken ct = default);
    Task<GuestDto> UpdateAsync(long id, UpdateGuestDto input, CancellationToken ct = default);
    Task DeleteAsync(long id, CancellationToken ct = default);
}

public interface IRoomService
{
    Task<IReadOnlyList<RoomDto>> GetAllAsync(CancellationToken ct = default);
    Task<RoomDto> GetByIdAsync(long id, CancellationToken ct = default);
    Task<IReadOnlyList<RoomDto>> GetAvailableAsync(RoomAvailabilityQuery query, CancellationToken ct = default);

    /// <returns>true — створено новий запис, false — оновлено існуючий.</returns>
    Task<(RoomDto Room, bool Created)> UpsertAsync(UpsertRoomDto input, CancellationToken ct = default);

    Task DeactivateAsync(long id, CancellationToken ct = default);
}

public interface IBookingService
{
    Task<BookingDto> GetByIdAsync(long id, CancellationToken ct = default);
    Task<PagedResultDto<BookingSummaryDto>> GetPagedAsync(BookingListQuery query, CancellationToken ct = default);
    Task<IReadOnlyList<BookingStatusChangeDto>> GetHistoryAsync(long id, CancellationToken ct = default);

    /// <summary>
    /// ТРАНЗАКЦІЙНА операція: (1) знайти або створити гостя (GuestRepository, ADO.NET) +
    /// (2) створити бронювання (BookingRepository, Dapper → usp_Booking_Create). Або обидві, або жодна.
    /// </summary>
    Task<BookingDto> CreateAsync(CreateBookingDto input, CancellationToken ct = default);

    /// <summary>Лаб. 09: оновити деталі (Pending / Confirmed); власник або admin / manager.</summary>
    Task<BookingDto> UpdateAsync(long id, UpdateBookingDto input, string? expectedRowVersion, CancellationToken ct = default);

    Task<BookingDto> ConfirmAsync(long id, string? expectedRowVersion, CancellationToken ct = default);
    Task<BookingDto> CancelAsync(long id, string? reason, string? expectedRowVersion, CancellationToken ct = default);
    Task<BookingDto> CheckInAsync(long id, string? expectedRowVersion, CancellationToken ct = default);
    Task<BookingDto> CheckOutAsync(long id, string? expectedRowVersion, CancellationToken ct = default);
    Task DeleteAsync(long id, CancellationToken ct = default);
}

public interface IPaymentService
{
    Task<IReadOnlyList<PaymentDto>> GetByBookingAsync(long bookingId, CancellationToken ct = default);

    /// <summary>
    /// ТРАНЗАКЦІЙНА операція: (1) записати платіж (PaymentRepository) +
    /// (2) за повної оплати перевести бронювання в Paid (BookingRepository → usp_Booking_ChangeStatus).
    /// idempotencyKey захищає від повторного списання при повторній відправці запиту.
    /// </summary>
    Task<PaymentResultDto> PayAsync(long bookingId, CreatePaymentDto input, string? idempotencyKey,
        CancellationToken ct = default);
}
