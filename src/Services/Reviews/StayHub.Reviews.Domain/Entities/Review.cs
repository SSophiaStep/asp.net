using MongoDB.Bson;
using StayHub.Reviews.Domain.Common;
using StayHub.Reviews.Domain.Exceptions;
using StayHub.Reviews.Domain.ValueObjects;

namespace StayHub.Reviews.Domain.Entities;

/// <summary>
/// Відгук гостя про готель — документ колекції reviews (структура з Лаб. 01).
/// Вкладені документи: author (Value Object), stay (Value Object), comments (масив), subRatings (гнучкий словник).
/// Посилання на інші сервіси без FK: hotelId (Catalog), bookingId (Booking), discussionId (discussions).
/// Стан змінюється лише публічними методами; порушення правил — DomainException.
/// </summary>
public class Review : BaseEntity
{
    public const int MaxComments = 50;
    public const int MaxPhotos = 20;
    public const int CurrentSchemaVersion = 2;

    private List<Comment> _comments = [];            // не readonly: заповнюється при десеріалізації
    private List<string> _photos = [];
    private Dictionary<string, int> _subRatings = [];

    public long HotelId { get; private set; }
    public string HotelName { get; private set; } = "";          // денормалізовано з Каталогу
    public string? RoomTypeName { get; private set; }              // денормалізовано з Каталогу
    public long? BookingId { get; private set; }                   // підтверджене проживання (Booking)
    public StayPeriod? Stay { get; private set; }                  // знімок з Booking
    public Author Author { get; private set; } = null!;
    public Rating Rating { get; private set; } = null!;
    public string? Title { get; private set; }
    public string Text { get; private set; } = "";
    public TripType? TripType { get; private set; }
    public string? Language { get; private set; }
    public ObjectId? DiscussionId { get; private set; }
    public int HelpfulVotes { get; private set; }
    public ReviewStatus Status { get; private set; }
    public int SchemaVersion { get; private set; } = CurrentSchemaVersion;

    public IReadOnlyCollection<Comment> Comments => _comments.AsReadOnly();
    public IReadOnlyCollection<string> Photos => _photos.AsReadOnly();
    public IReadOnlyDictionary<string, int> SubRatings => _subRatings;

    private Review() { }                                           // для десеріалізації

    public Review(long hotelId, string hotelName, Author author, Rating rating, string text,
        string? title = null, string? roomTypeName = null, TripType? tripType = null, string? language = null,
        long? bookingId = null, StayPeriod? stay = null)
    {
        if (hotelId <= 0) throw new DomainException("HotelId must be positive");
        if (string.IsNullOrWhiteSpace(hotelName)) throw new DomainException("HotelName is required");
        if (bookingId is <= 0) throw new DomainException("BookingId must be positive");
        if (bookingId is not null && stay is null) throw new DomainException("Stay period is required for a verified review");

        HotelId = hotelId;
        HotelName = hotelName.Trim();
        RoomTypeName = roomTypeName;
        Author = author ?? throw new DomainException("Author is required");
        BookingId = bookingId;
        Stay = stay;
        Status = ReviewStatus.Published;
        SetContent(rating, title, text, tripType, language);
    }

    /// <summary>Редагування автором. Оцінка й текст перевіряються так само, як при створенні.</summary>
    public void Edit(Rating rating, string? title, string text, TripType? tripType, string? language)
    {
        if (Status == ReviewStatus.Hidden) throw new DomainException("Hidden review cannot be edited");
        SetContent(rating, title, text, tripType, language);
        Touch();
    }

    public void SetSubRatings(IReadOnlyDictionary<string, int> subRatings)
    {
        foreach (var (aspect, value) in subRatings)
        {
            if (string.IsNullOrWhiteSpace(aspect) || aspect.Length > 30)
                throw new DomainException("Sub-rating aspect must be 1..30 characters");
            if (value is < Rating.Min or > Rating.Max)
                throw new DomainException($"Sub-rating '{aspect}' must be between 1 and 5");
        }

        _subRatings.Clear();
        foreach (var (aspect, value) in subRatings) _subRatings[aspect.Trim()] = value;
        Touch();
    }

    public void AddPhoto(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) throw new DomainException("Photo URL is required");
        if (_photos.Count >= MaxPhotos) throw new DomainException($"A review can have at most {MaxPhotos} photos");
        _photos.Add(url.Trim());
        Touch();
    }

    public Comment AddComment(string authorName, CommentKind kind, string text)
    {
        if (Status == ReviewStatus.Hidden) throw new DomainException("Cannot comment on a hidden review");
        if (_comments.Count >= MaxComments)
            throw new DomainException($"A review can have at most {MaxComments} embedded comments");

        var comment = new Comment(authorName, kind, text);
        _comments.Add(comment);
        Touch();
        return comment;
    }

    public void RemoveComment(ObjectId commentId)
    {
        var comment = _comments.FirstOrDefault(c => c.CommentId == commentId)
                      ?? throw NotFoundException.For("Comment", commentId);
        _comments.Remove(comment);
        Touch();
    }

    public void MarkHelpful()
    {
        if (Status != ReviewStatus.Published) throw new DomainException("Only published review can be voted");
        HelpfulVotes++;
        Touch();
    }

    public void Publish()
    {
        if (Status == ReviewStatus.Published) throw new DomainException("Review is already published");
        Status = ReviewStatus.Published;
        Touch();
    }

    public void Hide()
    {
        if (Status == ReviewStatus.Hidden) throw new DomainException("Review is already hidden");
        Status = ReviewStatus.Hidden;
        Touch();
    }

    public void LinkDiscussion(ObjectId discussionId)
    {
        DiscussionId = discussionId;
        Touch();
    }

    /// <summary>Оновлення денормалізованої назви готелю (подія HotelRenamed з Каталогу).</summary>
    public void RenameHotel(string hotelName)
    {
        if (string.IsNullOrWhiteSpace(hotelName)) throw new DomainException("HotelName is required");
        HotelName = hotelName.Trim();
        Touch();
    }

    private void SetContent(Rating rating, string? title, string text, TripType? tripType, string? language)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new DomainException("Review text is required");
        if (text.Length > 5000) throw new DomainException("Review text must be at most 5000 characters");
        if (title is { Length: > 200 }) throw new DomainException("Title must be at most 200 characters");

        Rating = rating ?? throw new DomainException("Rating is required");
        Title = string.IsNullOrWhiteSpace(title) ? null : title.Trim();
        Text = text.Trim();
        TripType = tripType;
        Language = language;
    }
}

/// <summary>Коментар — вкладений документ у масиві comments відгуку (Лаб. 01).</summary>
public class Comment
{
    public ObjectId CommentId { get; private set; } = ObjectId.GenerateNewId();
    public string Author { get; private set; } = "";
    public CommentKind Kind { get; private set; }
    public string Text { get; private set; } = "";
    public DateTime CreatedAt { get; private set; } = DateTime.UtcNow;

    private Comment() { }                                          // для десеріалізації

    internal Comment(string author, CommentKind kind, string text)
    {
        if (string.IsNullOrWhiteSpace(author)) throw new DomainException("Comment author is required");
        if (string.IsNullOrWhiteSpace(text)) throw new DomainException("Comment text is required");
        if (text.Length > 2000) throw new DomainException("Comment must be at most 2000 characters");

        Author = author.Trim();
        Kind = kind;
        Text = text.Trim();
    }
}
