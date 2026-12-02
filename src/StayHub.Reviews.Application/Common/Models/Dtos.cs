namespace StayHub.Reviews.Application.Common.Models;

public sealed record AuthorDto(long GuestId, string DisplayName, string? Country);

public sealed record CommentDto(string CommentId, string Author, string Kind, string Text, DateTime CreatedAt);

public sealed record StayDto(DateTime CheckIn, DateTime CheckOut, int Nights);

/// <summary>Повний відгук (GET by id). Version повертається також в ETag.</summary>
public sealed record ReviewDto(
    string Id,
    long HotelId,
    string HotelName,
    string? RoomTypeName,
    long? BookingId,
    StayDto? Stay,
    AuthorDto Author,
    int Rating,
    IReadOnlyDictionary<string, int> SubRatings,
    string? Title,
    string Text,
    string? TripType,
    string? Language,
    IReadOnlyList<string> Photos,
    IReadOnlyList<CommentDto> Comments,
    string? DiscussionId,
    int HelpfulVotes,
    string Status,
    DateTime CreatedAt,
    DateTime? UpdatedAt,
    int Version);

/// <summary>Елемент списку — проєкція лише потрібних полів (commentsCount рахує MongoDB).</summary>
public sealed record ReviewListItemDto(
    string Id,
    long HotelId,
    string HotelName,
    string AuthorName,
    int Rating,
    string? Title,
    string Text,
    int CommentsCount,
    int HelpfulVotes,
    bool HasPhotos,
    string Status,
    DateTime CreatedAt,
    int Version);

/// <summary>Агрегований рейтинг готелю ($group в aggregation pipeline).</summary>
public sealed record HotelRatingDto(
    long HotelId,
    string HotelName,
    double AverageRating,
    int ReviewsCount,
    IReadOnlyDictionary<string, int> Distribution,
    IReadOnlyDictionary<string, double> SubRatingsAverage);

public sealed record MessagePreviewDto(string MessageId, string Author, string Text, DateTime CreatedAt);

public sealed record DiscussionDto(
    string Id,
    long HotelId,
    string HotelName,
    string? ReviewId,
    string Topic,
    IReadOnlyList<string> Tags,
    AuthorDto CreatedBy,
    int MessagesCount,
    IReadOnlyList<MessagePreviewDto> LastMessages,
    string Status,
    DateTime CreatedAt,
    DateTime LastActivityAt,
    int Version);

public sealed record MessageDto(
    string Id,
    string DiscussionId,
    AuthorDto Author,
    bool IsStaff,
    string Text,
    string? ReplyTo,
    DateTime CreatedAt);
