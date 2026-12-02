using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Conventions;
using MongoDB.Bson.Serialization.Serializers;
using StayHub.Reviews.Domain.Common;
using StayHub.Reviews.Domain.Entities;
using StayHub.Reviews.Domain.ValueObjects;

namespace StayHub.Reviews.Infrastructure.Persistence;

/// <summary>
/// BSON-мапінг доменних класів БЕЗ атрибутів у Domain (BsonClassMap). Реєструється один раз до першого звернення до БД.
/// Конвенції: camelCase-імена (як у документах Лаб. 01), ігнорування зайвих полів (гнучка схема),
/// пропуск null-полів. Приватні поля-колекції (_comments, _photos…) мапляться явно;
/// незмінні Value Objects створюються через конструктор (MapCreator).
/// </summary>
public static class MongoMappings
{
    private static readonly object Sync = new();
    private static bool _registered;

    public static void Register()
    {
        lock (Sync)
        {
            if (_registered) return;

            ConventionRegistry.Register("stayhub-reviews", new ConventionPack
            {
                new CamelCaseElementNameConvention(),
                new IgnoreExtraElementsConvention(true),
                new IgnoreIfNullConvention(true)
            }, t => t.Namespace?.StartsWith("StayHub.Reviews", StringComparison.Ordinal) == true);

            // власні серіалізатори: Rating → int; enum → camelCase-рядок ("published", "hotelReply")
            BsonSerializer.TryRegisterSerializer(new RatingSerializer());
            BsonSerializer.TryRegisterSerializer(new CamelCaseEnumSerializer<ReviewStatus>());
            BsonSerializer.TryRegisterSerializer(new CamelCaseEnumSerializer<CommentKind>());
            BsonSerializer.TryRegisterSerializer(new CamelCaseEnumSerializer<TripType>());
            BsonSerializer.TryRegisterSerializer(new CamelCaseEnumSerializer<DiscussionStatus>());

            BsonClassMap.TryRegisterClassMap<BaseEntity>(cm =>
            {
                cm.AutoMap();
                cm.MapIdMember(e => e.Id).SetSerializer(new ObjectIdSerializer());
                cm.MapMember(e => e.CreatedAt).SetSerializer(new DateTimeSerializer(DateTimeKind.Utc));
                cm.MapMember(e => e.UpdatedAt).SetSerializer(new NullableSerializer<DateTime>(new DateTimeSerializer(DateTimeKind.Utc)));
            });

            // Сутності мапляться ЯВНО (без AutoMap): інакше конвенція драйвера зареєструє публічний конструктор
            // з валідацією як creator. Десеріалізація йде через приватний конструктор без параметрів + private set.
            BsonClassMap.TryRegisterClassMap<Review>(cm =>
            {
                Entity(cm);
                Prop(cm, r => r.HotelId);
                Prop(cm, r => r.HotelName);
                Prop(cm, r => r.RoomTypeName);
                Prop(cm, r => r.BookingId);
                Prop(cm, r => r.Stay);
                Prop(cm, r => r.Author);
                Prop(cm, r => r.Rating);
                Prop(cm, r => r.Title);
                Prop(cm, r => r.Text);
                Prop(cm, r => r.TripType);
                Prop(cm, r => r.Language);
                Prop(cm, r => r.DiscussionId);
                Prop(cm, r => r.HelpfulVotes);
                Prop(cm, r => r.Status);
                Prop(cm, r => r.SchemaVersion);
                cm.MapField("_comments").SetElementName("comments");                      // приватне поле
                cm.MapField("_photos").SetElementName("photos")
                    .SetShouldSerializeMethod(o => ((Review)o).Photos.Count > 0);          // поле лише в частини документів
                cm.MapField("_subRatings").SetElementName("subRatings")
                    .SetShouldSerializeMethod(o => ((Review)o).SubRatings.Count > 0);
            });

            BsonClassMap.TryRegisterClassMap<Comment>(cm =>
            {
                cm.SetIgnoreExtraElements(true);
                Prop(cm, c => c.CommentId);
                Prop(cm, c => c.Author);
                Prop(cm, c => c.Kind);
                Prop(cm, c => c.Text);
                Prop(cm, c => c.CreatedAt).SetSerializer(new DateTimeSerializer(DateTimeKind.Utc));
            });

            BsonClassMap.TryRegisterClassMap<Discussion>(cm =>
            {
                Entity(cm);
                Prop(cm, d => d.HotelId);
                Prop(cm, d => d.HotelName);
                Prop(cm, d => d.ReviewId);
                Prop(cm, d => d.Topic);
                Prop(cm, d => d.CreatedBy);
                Prop(cm, d => d.MessagesCount);
                Prop(cm, d => d.Status);
                Prop(cm, d => d.LastActivityAt).SetSerializer(new DateTimeSerializer(DateTimeKind.Utc));
                cm.MapField("_lastMessages").SetElementName("lastMessages");
                cm.MapField("_tags").SetElementName("tags");
            });

            BsonClassMap.TryRegisterClassMap<Message>(cm =>
            {
                Entity(cm);
                Prop(cm, m => m.DiscussionId);
                Prop(cm, m => m.Author);
                Prop(cm, m => m.IsStaff);
                Prop(cm, m => m.Text);
                Prop(cm, m => m.ReplyTo);
            });

            BsonClassMap.TryRegisterClassMap<Author>(cm =>
            {
                cm.MapProperty(a => a.GuestId).SetElementName("guestId");
                cm.MapProperty(a => a.DisplayName).SetElementName("displayName");
                cm.MapProperty(a => a.Country).SetElementName("country").SetIgnoreIfNull(true).SetDefaultValue((string?)null);   // поле може бути відсутнім
                cm.SetIgnoreExtraElements(true);
                cm.MapCreator(a => new Author(a.GuestId, a.DisplayName, a.Country));      // незмінний VO
            });

            BsonClassMap.TryRegisterClassMap<StayPeriod>(cm =>
            {
                cm.MapProperty(s => s.CheckIn).SetElementName("checkIn");
                cm.MapProperty(s => s.CheckOut).SetElementName("checkOut");
                cm.SetIgnoreExtraElements(true);                                          // "nights" з Лаб. 01
                cm.MapCreator(s => new StayPeriod(s.CheckIn, s.CheckOut));
            });

            BsonClassMap.TryRegisterClassMap<MessagePreview>(cm =>
            {
                cm.MapProperty(p => p.MessageId).SetElementName("messageId");
                cm.MapProperty(p => p.Author).SetElementName("author");
                cm.MapProperty(p => p.Text).SetElementName("text");
                cm.MapProperty(p => p.CreatedAt).SetElementName("createdAt");
                cm.SetIgnoreExtraElements(true);
                cm.MapCreator(p => new MessagePreview(p.MessageId, p.Author, p.Text, p.CreatedAt));
            });

            _registered = true;
        }
    }

    private static void Entity<T>(BsonClassMap<T> cm)
    {
        cm.SetIgnoreExtraElements(true);                 // гнучка схема: зайві поля документа ігноруються
    }

    /// <summary>Явний мапінг властивості: camelCase-ім'я, null-значення не записуються.</summary>
    private static BsonMemberMap Prop<T, TMember>(BsonClassMap<T> cm, System.Linq.Expressions.Expression<Func<T, TMember>> member)
    {
        var map = cm.MapProperty(member);
        var name = map.MemberName;
        return map.SetElementName(char.ToLowerInvariant(name[0]) + name[1..]).SetIgnoreIfNull(true);
    }
}

/// <summary>Value Object Rating зберігається як звичайне ціле число (rating: 5), як у Лаб. 01.</summary>
public sealed class RatingSerializer : SerializerBase<Rating>
{
    public override Rating Deserialize(BsonDeserializationContext context, BsonDeserializationArgs args)
    {
        var reader = context.Reader;
        return reader.CurrentBsonType switch
        {
            BsonType.Int32 => new Rating(reader.ReadInt32()),
            BsonType.Int64 => new Rating((int)reader.ReadInt64()),
            BsonType.Double => new Rating((int)reader.ReadDouble()),
            _ => throw new FormatException($"Cannot deserialize Rating from {reader.CurrentBsonType}")
        };
    }

    public override void Serialize(BsonSerializationContext context, BsonSerializationArgs args, Rating value)
        => context.Writer.WriteInt32(value.Value);
}

/// <summary>Enum ↔ camelCase-рядок ("HotelReply" ↔ "hotelReply").</summary>
public sealed class CamelCaseEnumSerializer<TEnum> : StructSerializerBase<TEnum> where TEnum : struct, Enum
{
    public override TEnum Deserialize(BsonDeserializationContext context, BsonDeserializationArgs args)
    {
        var reader = context.Reader;
        if (reader.CurrentBsonType == BsonType.Int32) return (TEnum)Enum.ToObject(typeof(TEnum), reader.ReadInt32());
        var text = reader.ReadString();
        return Enum.TryParse<TEnum>(text, ignoreCase: true, out var value)
            ? value
            : throw new FormatException($"'{text}' is not a valid {typeof(TEnum).Name}");
    }

    public override void Serialize(BsonSerializationContext context, BsonSerializationArgs args, TEnum value)
    {
        var s = value.ToString();
        context.Writer.WriteString(char.ToLowerInvariant(s[0]) + s[1..]);
    }
}
