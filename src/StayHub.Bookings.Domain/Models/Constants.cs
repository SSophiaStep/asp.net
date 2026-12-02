namespace StayHub.Bookings.Domain.Models;

/// <summary>Статуси бронювання (CHECK CK_Bookings_Status). Аналог OrderStatus в eShop.</summary>
public static class BookingStatus
{
    public const string Pending = "Pending";
    public const string Confirmed = "Confirmed";
    public const string Paid = "Paid";
    public const string CheckedIn = "CheckedIn";
    public const string CheckedOut = "CheckedOut";
    public const string Cancelled = "Cancelled";

    public static readonly IReadOnlyList<string> All =
        [Pending, Confirmed, Paid, CheckedIn, CheckedOut, Cancelled];

    /// <summary>
    /// Допустимі переходи. Те саме правило перевіряє процедура usp_Booking_ChangeStatus —
    /// у BLL воно дублюється лише для раннього зрозумілого повідомлення.
    /// </summary>
    public static bool CanTransition(string from, string to) => (from, to) switch
    {
        (Pending, Confirmed) or (Pending, Cancelled) => true,
        (Confirmed, Paid) or (Confirmed, Cancelled) => true,
        (Paid, CheckedIn) => true,
        (CheckedIn, CheckedOut) => true,
        _ => false
    };
}

public static class PaymentMethod
{
    public const string Card = "Card";
    public const string Cash = "Cash";
    public const string BankTransfer = "BankTransfer";

    public static readonly IReadOnlyList<string> All = [Card, Cash, BankTransfer];
}

/// <summary>Номери керованих помилок THROW із процедур Лаб. 01 (db/procedures.sql).</summary>
public static class SqlErrorCodes
{
    public const int BookingNotFound = 50001;
    public const int UnknownStatus = 50002;
    public const int InvalidTransition = 50003;
    public const int NotFullyPaid = 50004;
    public const int ConcurrencyConflict = 50005;
    public const int GuestNotFound = 50006;
    public const int InvalidDates = 50007;
    public const int RoomNotFound = 50008;
    public const int RoomNotAvailable = 50009;
    public const int CapacityExceeded = 50010;
    public const int PaymentNotAllowed = 50011;
    public const int PaymentExceedsDue = 50012;
    public const int DeleteNotAllowed = 50013;
    public const int InvalidInput = 50014;

    public const int UniqueIndexViolation = 2601;
    public const int UniqueConstraintViolation = 2627;
    public const int ForeignKeyViolation = 547;
}
