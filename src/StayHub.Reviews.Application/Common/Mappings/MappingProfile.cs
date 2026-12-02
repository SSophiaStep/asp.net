using AutoMapper;
using MongoDB.Bson;
using StayHub.Reviews.Application.Common.Models;
using StayHub.Reviews.Domain.Entities;
using StayHub.Reviews.Domain.ValueObjects;

namespace StayHub.Reviews.Application.Common.Mappings;

/// <summary>
/// Entity → DTO. BSON-типи (ObjectId → string), Value Objects (Rating → int, Author → AuthorDto),
/// enum → camelCase-рядок (як у документах Лаб. 01), вкладені документи й масиви.
/// </summary>
public class MappingProfile : Profile
{
    public MappingProfile()
    {
        CreateMap<ObjectId, string>().ConvertUsing(id => id.ToString());
        CreateMap<Rating, int>().ConvertUsing(r => r.Value);
        CreateMap<ReviewStatus, string>().ConvertUsing(s => EnumText.ToCamel(s));
        CreateMap<CommentKind, string>().ConvertUsing(k => EnumText.ToCamel(k));
        CreateMap<TripType, string>().ConvertUsing(t => EnumText.ToCamel(t));
        CreateMap<DiscussionStatus, string>().ConvertUsing(s => EnumText.ToCamel(s));

        CreateMap<Author, AuthorDto>();
        CreateMap<StayPeriod, StayDto>();
        CreateMap<Comment, CommentDto>();
        CreateMap<Review, ReviewDto>();

        CreateMap<MessagePreview, MessagePreviewDto>();
        CreateMap<Discussion, DiscussionDto>();
        CreateMap<Message, MessageDto>();
    }
}

/// <summary>Перетворення enum ↔ camelCase-рядок ("HotelReply" ↔ "hotelReply").</summary>
public static class EnumText
{
    public static string ToCamel<TEnum>(TEnum value) where TEnum : struct, Enum
    {
        var s = value.ToString();
        return char.ToLowerInvariant(s[0]) + s[1..];
    }

    public static bool TryParse<TEnum>(string? value, out TEnum result) where TEnum : struct, Enum
        => Enum.TryParse(value, ignoreCase: true, out result) && Enum.IsDefined(result);
}
