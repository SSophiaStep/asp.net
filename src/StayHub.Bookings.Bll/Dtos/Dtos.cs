using System.ComponentModel.DataAnnotations;

namespace StayHub.Bookings.Bll.Dtos;

// =====================================================================
// DTO — лише дані, без логіки. Вхідні DTO мають атрибути DataAnnotations:
// [ApiController] відхиляє некоректний запит (400) ще до виклику сервісу.
// =====================================================================

// ------------------------------------------------------------------ Guests

public class GuestDto
{
    public long Id { get; set; }
    public string Email { get; set; } = "";
    public string FullName { get; set; } = "";
    public string? Phone { get; set; }
    public string Country { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }

    /// <summary>Токен оптимістичної конкурентності (base64 від ROWVERSION) — передайте його в PUT.</summary>
    public string RowVersion { get; set; } = "";
}

public class CreateGuestDto
{
    [Required, EmailAddress, StringLength(256)]
    public string Email { get; set; } = "";

    [Required, StringLength(200, MinimumLength = 2)]
    public string FullName { get; set; } = "";

    [Phone, StringLength(30)]
    public string? Phone { get; set; }

    [RegularExpression("^[A-Za-z]{2}$", ErrorMessage = "Country must be an ISO 3166-1 alpha-2 code, e.g. UA")]
    public string Country { get; set; } = "UA";
}

public class UpdateGuestDto : CreateGuestDto
{
    /// <summary>RowVersion, отриманий при читанні. Якщо не передано — перевірка конкурентності не виконується.</summary>
    public string? RowVersion { get; set; }
}

// ------------------------------------------------------------------ Rooms

public class RoomDto
{
    public long Id { get; set; }
    public long HotelId { get; set; }
    public string HotelName { get; set; } = "";
    public string RoomNumber { get; set; } = "";
    public string RoomTypeName { get; set; } = "";
    public byte Capacity { get; set; }
    public decimal PricePerNight { get; set; }
    public bool IsActive { get; set; }
    public DateTime SyncedAt { get; set; }
}

/// <summary>Синхронізація копії номера з Каталогу (імітація події RoomCreated/RoomUpdated).</summary>
public class UpsertRoomDto
{
    [Range(1, long.MaxValue)] public long Id { get; set; }
    [Range(1, long.MaxValue)] public long HotelId { get; set; }
    [Required, StringLength(200)] public string HotelName { get; set; } = "";
    [Required, StringLength(10)] public string RoomNumber { get; set; } = "";
    [Required, StringLength(100)] public string RoomTypeName { get; set; } = "";
    [Range(1, 10)] public byte Capacity { get; set; }
    [Range(typeof(decimal), "0.01", "1000000")] public decimal PricePerNight { get; set; }
    public bool IsActive { get; set; } = true;
}

public class RoomAvailabilityQuery
{
    [Required] public DateTime? CheckIn { get; set; }
    [Required] public DateTime? CheckOut { get; set; }
    [Range(1, 10)] public int Guests { get; set; } = 1;
    public long? HotelId { get; set; }
}

// ------------------------------------------------------------------ Bookings

public class BookingDetailsDto
{
    public byte AdultsCount { get; set; }
    public byte ChildrenCount { get; set; }
    public TimeSpan? EstimatedArrivalTime { get; set; }
    public string? ContactPhone { get; set; }
    public string? SpecialRequests { get; set; }
}

/// <summary>Номер у бронюванні. HotelName/RoomNumber/RoomTypeName/PricePerNight — знімок на момент бронювання.</summary>
public class BookingRoomDto
{
    public long RoomId { get; set; }
    public string HotelName { get; set; } = "";
    public string RoomNumber { get; set; } = "";
    public string RoomTypeName { get; set; } = "";
    public decimal PricePerNight { get; set; }
    public short Nights { get; set; }
    public decimal Discount { get; set; }
    public decimal LineTotal { get; set; }
}

public class BookingSummaryDto
{
    public long Id { get; set; }
    public string BookingNumber { get; set; } = "";
    public long GuestId { get; set; }
    public DateTime CheckInDate { get; set; }
    public DateTime CheckOutDate { get; set; }
    public int Nights { get; set; }
    public string Status { get; set; } = "";
    public decimal TotalAmount { get; set; }
    public string Currency { get; set; } = "";
    public DateTime CreatedAt { get; set; }
}

public class BookingDto : BookingSummaryDto
{
    public decimal PaidAmount { get; set; }
    public decimal AmountDue { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public BookingDetailsDto? Details { get; set; }
    public List<BookingRoomDto> Rooms { get; set; } = [];

    /// <summary>Токен конкурентності (base64 ROWVERSION) — передавайте в заголовку If-Match при зміні статусу.</summary>
    public string RowVersion { get; set; } = "";
}

public class CreateBookingDto : IValidatableObject
{
    /// <summary>Існуючий гість. Або GuestId, або Guest (знайти за email / створити).</summary>
    [Range(1, long.MaxValue)]
    public long? GuestId { get; set; }

    /// <summary>Новий гість: якщо гостя з таким email немає — його буде створено в тій самій транзакції.</summary>
    public CreateGuestDto? Guest { get; set; }

    [Required] public DateTime? CheckInDate { get; set; }
    [Required] public DateTime? CheckOutDate { get; set; }

    [Required, MinLength(1), MaxLength(10)]
    public List<long> RoomIds { get; set; } = [];

    [Range(1, 20)] public byte AdultsCount { get; set; } = 1;
    [Range(0, 20)] public byte ChildrenCount { get; set; }

    [StringLength(1000)] public string? SpecialRequests { get; set; }
    [Phone, StringLength(30)] public string? ContactPhone { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if ((GuestId is null) == (Guest is null))
            yield return new ValidationResult("Specify exactly one of GuestId or Guest", [nameof(GuestId), nameof(Guest)]);

        if (CheckInDate is not null && CheckOutDate is not null && CheckOutDate.Value.Date <= CheckInDate.Value.Date)
            yield return new ValidationResult("CheckOutDate must be later than CheckInDate", [nameof(CheckOutDate)]);

        if (RoomIds.Any(id => id <= 0))
            yield return new ValidationResult("RoomIds must contain positive identifiers", [nameof(RoomIds)]);
    }
}

public class ChangeStatusDto
{
    [StringLength(500)] public string? Reason { get; set; }
}

public class BookingStatusChangeDto
{
    public string? OldStatus { get; set; }
    public string NewStatus { get; set; } = "";
    public DateTime ChangedAt { get; set; }
    public string? ChangedBy { get; set; }
    public string? Reason { get; set; }
}

public class BookingListQuery
{
    [Range(1, long.MaxValue)] public long? GuestId { get; set; }
    [RegularExpression("^(Pending|Confirmed|Paid|CheckedIn|CheckedOut|Cancelled)$")] public string? Status { get; set; }
    public DateTime? CheckInFrom { get; set; }
    public DateTime? CheckInTo { get; set; }
    [Range(1, int.MaxValue)] public int Page { get; set; } = 1;
    [Range(1, 100)] public int PageSize { get; set; } = 20;
}

// ------------------------------------------------------------------ Payments

public class PaymentDto
{
    public long Id { get; set; }
    public long BookingId { get; set; }
    public decimal Amount { get; set; }
    public string Method { get; set; } = "";
    public string? ExternalTransactionId { get; set; }
    public DateTime PaidAt { get; set; }
}

public class CreatePaymentDto
{
    [Range(typeof(decimal), "0.01", "10000000")]
    public decimal Amount { get; set; }

    [Required, RegularExpression("^(Card|Cash|BankTransfer)$", ErrorMessage = "Method must be Card, Cash or BankTransfer")]
    public string Method { get; set; } = "Card";
}

/// <summary>Результат оплати: платіж + новий стан бронювання.</summary>
public class PaymentResultDto
{
    public PaymentDto Payment { get; set; } = new();
    public string BookingStatus { get; set; } = "";
    public decimal PaidAmount { get; set; }
    public decimal AmountDue { get; set; }

    /// <summary>true — запит з тим самим Idempotency-Key уже оброблявся, повернуто існуючий платіж.</summary>
    public bool IsReplay { get; set; }
}

// ------------------------------------------------------------------ Paging

public class PagedResultDto<T>
{
    public IReadOnlyList<T> Items { get; set; } = [];
    public int Page { get; set; }
    public int PageSize { get; set; }
    public int TotalCount { get; set; }
    public int TotalPages => PageSize == 0 ? 0 : (int)Math.Ceiling(TotalCount / (double)PageSize);
}
