using FluentValidation;
using MongoDB.Bson;
using StayHub.Reviews.Application.Common.Mappings;
using StayHub.Reviews.Domain.Entities;

namespace StayHub.Reviews.Application.Common.Validation;

/// <summary>Спільні правила валідації, зокрема MongoDB-специфічні (рядок ObjectId).</summary>
public static class Rules
{
    public static bool IsObjectId(string? value) => ObjectId.TryParse(value, out _);

    public static IRuleBuilderOptions<T, string> MustBeObjectId<T>(this IRuleBuilder<T, string> rule)
        => rule.NotEmpty().Must(IsObjectId).WithMessage("{PropertyName} must be a valid 24-character hex ObjectId");

    public static IRuleBuilderOptions<T, string?> MustBeObjectIdIfPresent<T>(this IRuleBuilder<T, string?> rule)
        => rule.Must(v => v is null || IsObjectId(v)).WithMessage("{PropertyName} must be a valid 24-character hex ObjectId");

    public static IRuleBuilderOptions<T, string?> MustBeEnum<T, TEnum>(this IRuleBuilder<T, string?> rule)
        where TEnum : struct, Enum
        => rule.Must(v => v is null || EnumText.TryParse<TEnum>(v, out _))
            .WithMessage($"{{PropertyName}} must be one of: {string.Join(", ", Enum.GetNames<TEnum>().Select(n => char.ToLowerInvariant(n[0]) + n[1..]))}");

    public static IRuleBuilderOptions<T, IReadOnlyDictionary<string, int>?> ValidSubRatings<T>(
        this IRuleBuilder<T, IReadOnlyDictionary<string, int>?> rule)
        => rule.Must(d => d is null || (d.Count <= 10 && d.All(kv =>
                !string.IsNullOrWhiteSpace(kv.Key) && kv.Key.Length <= 30 && kv.Value is >= 1 and <= 5)))
            .WithMessage("SubRatings: up to 10 aspects (1..30 chars), each value 1..5");

    public static TripType? ParseTripType(string? value)
        => value is null ? null : EnumText.TryParse<TripType>(value, out var t) ? t : null;
}
