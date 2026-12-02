namespace StayHub.Bookings.Domain.Models;

/// <summary>Гість (таблиця dbo.Guests). Аналог Buyer в eShop.</summary>
public class Guest
{
    public long Id { get; set; }
    public string Email { get; set; } = "";
    public string FullName { get; set; } = "";
    public string? Phone { get; set; }
    public string Country { get; set; } = "UA";
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; }
    public byte[] RowVersion { get; set; } = [];
}

/// <summary>
/// Номер — ЛОКАЛЬНА КОПІЯ довідника Каталогу (таблиця dbo.Rooms).
/// Id збігається з Rooms.Id у StayHub_Catalog; FK на Каталог немає.
/// </summary>
public class Room
{
    public long Id { get; set; }
    public long HotelId { get; set; }
    public string HotelName { get; set; } = "";
    public string RoomNumber { get; set; } = "";
    public string RoomTypeName { get; set; } = "";
    public byte Capacity { get; set; }
    public decimal PricePerNight { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime SyncedAt { get; set; }
}

/// <summary>Корінь агрегату «Бронювання» (dbo.Bookings). Аналог Order в eShop.</summary>
public class Booking
{
    public long Id { get; set; }
    public string BookingNumber { get; set; } = "";
    public long GuestId { get; set; }
    public DateTime CheckInDate { get; set; }
    public DateTime CheckOutDate { get; set; }
    public string Status { get; set; } = BookingStatus.Pending;
    public decimal TotalAmount { get; set; }
    public string Currency { get; set; } = "UAH";
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public bool IsDeleted { get; set; }
    public byte[] RowVersion { get; set; } = [];

    public BookingDetails? Details { get; set; }
    public List<BookingRoom> Rooms { get; set; } = [];

    public int Nights => (CheckOutDate.Date - CheckInDate.Date).Days;
}

/// <summary>1:1 з Bookings (dbo.BookingDetails).</summary>
public class BookingDetails
{
    public long BookingId { get; set; }
    public byte AdultsCount { get; set; } = 1;
    public byte ChildrenCount { get; set; }
    public TimeSpan? EstimatedArrivalTime { get; set; }
    public string? ContactPhone { get; set; }
    public string? SpecialRequests { get; set; }
}

/// <summary>
/// M:N Bookings ↔ Rooms (dbo.BookingRooms). Аналог OrderItem в eShop:
/// HotelName, RoomNumber, RoomTypeName, PricePerNight — ЗНІМОК на момент бронювання.
/// </summary>
public class BookingRoom
{
    public long BookingId { get; set; }
    public long RoomId { get; set; }
    public string HotelName { get; set; } = "";
    public string RoomNumber { get; set; } = "";
    public string RoomTypeName { get; set; } = "";
    public decimal PricePerNight { get; set; }
    public short Nights { get; set; }
    public decimal Discount { get; set; }
    public decimal LineTotal { get; set; }
}

/// <summary>Платіж (dbo.Payments).</summary>
public class Payment
{
    public long Id { get; set; }
    public long BookingId { get; set; }
    public decimal Amount { get; set; }
    public string Method { get; set; } = PaymentMethod.Card;
    public string? ExternalTransactionId { get; set; }
    public DateTime PaidAt { get; set; }
    public string? CreatedBy { get; set; }
}

/// <summary>Запис журналу статусів (dbo.BookingStatusHistory).</summary>
public class BookingStatusChange
{
    public string? OldStatus { get; set; }
    public string NewStatus { get; set; } = "";
    public DateTime ChangedAt { get; set; }
    public string? ChangedBy { get; set; }
    public string? Reason { get; set; }
}

/// <summary>Сторінка результатів для пагінації.</summary>
public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount);
