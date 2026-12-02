using MongoDB.Bson;
using StayHub.Reviews.Domain.Common;
using StayHub.Reviews.Domain.Exceptions;
using StayHub.Reviews.Domain.ValueObjects;

namespace StayHub.Reviews.Domain.Entities;

/// <summary>
/// Обговорення готелю (колекція discussions). ГІБРИДНА модель з Лаб. 01:
/// вбудований прев'ю останніх 3 повідомлень + лічильник; повні повідомлення — у колекції messages.
/// </summary>
public class Discussion : BaseEntity
{
    public const int PreviewSize = 3;

    private List<MessagePreview> _lastMessages = [];  // не readonly: заповнюється при десеріалізації
    private List<string> _tags = [];

    public long HotelId { get; private set; }
    public string HotelName { get; private set; } = "";
    public ObjectId? ReviewId { get; private set; }
    public string Topic { get; private set; } = "";
    public Author CreatedBy { get; private set; } = null!;
    public int MessagesCount { get; private set; }
    public DiscussionStatus Status { get; private set; }
    public DateTime LastActivityAt { get; private set; }

    public IReadOnlyCollection<MessagePreview> LastMessages => _lastMessages.AsReadOnly();
    public IReadOnlyCollection<string> Tags => _tags.AsReadOnly();

    private Discussion() { }                                       // для десеріалізації

    public Discussion(long hotelId, string hotelName, string topic, Author createdBy,
        IEnumerable<string>? tags = null, ObjectId? reviewId = null)
    {
        if (hotelId <= 0) throw new DomainException("HotelId must be positive");
        if (string.IsNullOrWhiteSpace(hotelName)) throw new DomainException("HotelName is required");
        if (string.IsNullOrWhiteSpace(topic) || topic.Trim().Length is < 3 or > 200)
            throw new DomainException("Topic must be 3..200 characters");

        HotelId = hotelId;
        HotelName = hotelName.Trim();
        Topic = topic.Trim();
        CreatedBy = createdBy ?? throw new DomainException("Author is required");
        ReviewId = reviewId;
        Status = DiscussionStatus.Open;
        LastActivityAt = CreatedAt;
        foreach (var tag in tags ?? []) AddTag(tag);
    }

    /// <summary>Зареєструвати нове повідомлення: лічильник + прев'ю останніх PreviewSize повідомлень.</summary>
    public void RegisterMessage(Message message)
    {
        if (Status == DiscussionStatus.Closed) throw new DomainException("Discussion is closed");
        if (message.DiscussionId != Id) throw new DomainException("Message belongs to another discussion");

        MessagesCount++;
        _lastMessages.Add(new MessagePreview(message.Id, message.Author.DisplayName, message.Text, message.CreatedAt));
        if (_lastMessages.Count > PreviewSize) _lastMessages.RemoveRange(0, _lastMessages.Count - PreviewSize);
        LastActivityAt = message.CreatedAt;
        Touch();
    }

    public void Close()
    {
        if (Status == DiscussionStatus.Closed) throw new DomainException("Discussion is already closed");
        Status = DiscussionStatus.Closed;
        Touch();
    }

    public void Reopen()
    {
        if (Status == DiscussionStatus.Open) throw new DomainException("Discussion is already open");
        Status = DiscussionStatus.Open;
        Touch();
    }

    private void AddTag(string tag)
    {
        var normalized = tag.Trim().ToLowerInvariant();
        if (normalized.Length is < 1 or > 30) throw new DomainException("Tag must be 1..30 characters");
        if (!_tags.Contains(normalized)) _tags.Add(normalized);
    }
}

/// <summary>Прев'ю повідомлення, вбудоване в обговорення (текст обрізано до 200 символів).</summary>
public sealed class MessagePreview : ValueObject
{
    public const int MaxTextLength = 200;

    public ObjectId MessageId { get; }
    public string Author { get; }
    public string Text { get; }
    public DateTime CreatedAt { get; }

    public MessagePreview(ObjectId messageId, string author, string text, DateTime createdAt)
    {
        MessageId = messageId;
        Author = author;
        Text = text.Length <= MaxTextLength ? text : text[..(MaxTextLength - 1)] + "…";
        CreatedAt = createdAt;
    }

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return MessageId;
        yield return Author;
        yield return Text;
        yield return CreatedAt;
    }
}

/// <summary>Повідомлення обговорення (колекція messages, reference discussionId) — необмежена кількість.</summary>
public class Message : BaseEntity
{
    public ObjectId DiscussionId { get; private set; }
    public Author Author { get; private set; } = null!;
    public bool IsStaff { get; private set; }
    public string Text { get; private set; } = "";
    public ObjectId? ReplyTo { get; private set; }

    private Message() { }                                          // для десеріалізації

    public Message(ObjectId discussionId, Author author, string text, bool isStaff = false, ObjectId? replyTo = null)
    {
        if (discussionId == ObjectId.Empty) throw new DomainException("DiscussionId is required");
        if (string.IsNullOrWhiteSpace(text)) throw new DomainException("Message text is required");
        if (text.Length > 4000) throw new DomainException("Message must be at most 4000 characters");

        DiscussionId = discussionId;
        Author = author ?? throw new DomainException("Author is required");
        Text = text.Trim();
        IsStaff = isStaff;
        ReplyTo = replyTo;
    }
}
