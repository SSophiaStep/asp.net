namespace StayHub.Aggregator.Models;

// ---------------------------------------------------------------------------------------------
// Моделі відповідей мікросервісів — лише поля, потрібні Aggregator (решта ігнорується при
// десеріалізації). Aggregator не посилається на проєкти сервісів: контракт — це JSON їхнього API.
// ---------------------------------------------------------------------------------------------

/// <summary>bookings-api: GET /api/bookings/{id}</summary>
public sealed record BookingResponse(
    long Id, string BookingNumber, long GuestId, DateTime CheckInDate, DateTime CheckOutDate, int Nights,
    string Status, decimal TotalAmount, decimal PaidAmount, decimal AmountDue, string Currency, DateTime CreatedAt,
    IReadOnlyList<BookingRoomResponse> Rooms);

public sealed record BookingRoomResponse(
    long RoomId, string HotelName, string RoomNumber, string RoomTypeName, decimal PricePerNight, short Nights, decimal LineTotal);

/// <summary>bookings-api: GET /api/rooms/{id} — локальна копія номера з HotelId Каталогу.</summary>
public sealed record RoomResponse(long Id, long HotelId, string HotelName, string RoomNumber, string RoomTypeName, bool IsActive);

/// <summary>catalog-api: GET /api/hotels/{id}</summary>
public sealed record HotelResponse(
    int Id, string Name, string Slug, string City, string Address, byte StarRating, bool IsPublished,
    IReadOnlyList<RoomTypeResponse>? RoomTypes);

public sealed record RoomTypeResponse(int Id, string Name, byte Capacity, decimal BasePrice, string? BedType);

/// <summary>reviews-api: GET /api/hotels/{hotelId}/rating</summary>
public sealed record HotelRatingResponse(
    long HotelId, double AverageRating, int ReviewsCount, IReadOnlyDictionary<string, int>? Distribution,
    IReadOnlyDictionary<string, double>? SubRatingsAverage);

/// <summary>reviews-api: GET /api/reviews?hotelId=..&amp;pageSize=..</summary>
public sealed record ReviewsPageResponse(IReadOnlyList<ReviewItemResponse> Items, long TotalCount);

public sealed record ReviewItemResponse(
    string Id, long HotelId, string AuthorName, int Rating, string? Title, string Text, int HelpfulVotes, DateTime CreatedAt);
