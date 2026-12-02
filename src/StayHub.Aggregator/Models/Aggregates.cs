namespace StayHub.Aggregator.Models;

// ---------------------------------------------------------------------------------------------
// Агреговані DTO описують бізнес-сценарій («картка бронювання», «огляд готелю»),
// а не копіюють структури окремих сервісів. null-поля не серіалізуються (Program.cs).
// ---------------------------------------------------------------------------------------------

/// <summary>Повна картка бронювання: бронювання + готелі з Каталогу + рейтинг і свіжі відгуки.</summary>
public sealed record BookingCardDto(
    BookingSummary Booking,
    IReadOnlyList<HotelCard> Hotels,
    IReadOnlyList<string> Warnings,
    IReadOnlyDictionary<string, string> Sources);

public sealed record BookingSummary(
    long Id, string BookingNumber, long GuestId, DateOnly CheckIn, DateOnly CheckOut, int Nights, string Status,
    decimal TotalAmount, decimal PaidAmount, decimal AmountDue, string Currency,
    IReadOnlyList<BookedRoom> Rooms);

public sealed record BookedRoom(long RoomId, long? HotelId, string HotelName, string RoomNumber, string RoomType,
    decimal PricePerNight, decimal LineTotal);

/// <summary>Готель у картці: дані з catalog-api (опис) і reviews-api (рейтинг, відгуки).</summary>
public sealed record HotelCard(
    long HotelId,
    string Name,
    string? City = null,
    string? Address = null,
    byte? Stars = null,
    RatingSummary? Rating = null,
    IReadOnlyList<ReviewSnippet>? LatestReviews = null);

public sealed record RatingSummary(double Average, int ReviewsCount, IReadOnlyDictionary<string, double>? SubRatings = null);

public sealed record ReviewSnippet(string Id, string Author, int Rating, string? Title, string Text, DateTime CreatedAt);

/// <summary>Огляд готелю: каталог + рейтинг + свіжі відгуки (3 паралельні виклики).</summary>
public sealed record HotelOverviewDto(
    HotelCard Hotel,
    IReadOnlyList<RoomTypeResponse> RoomTypes,
    IReadOnlyList<string> Warnings,
    IReadOnlyDictionary<string, string> Sources);
