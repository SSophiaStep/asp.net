using StayHub.Reviews.Domain.Common;
using StayHub.Reviews.Domain.Exceptions;

namespace StayHub.Reviews.Domain.ValueObjects;

/// <summary>
/// Автор (вкладений документ author з Лаб. 01). GuestId — посилання на Guests.Id у сервісі Booking (без FK);
/// DisplayName — денормалізована копія, оновлюється подією GuestUpdated.
/// </summary>
public sealed class Author : ValueObject
{
    public long GuestId { get; }
    public string DisplayName { get; }
    public string? Country { get; }

    public Author(long guestId, string displayName, string? country = null)
    {
        if (guestId < 0) throw new DomainException("GuestId cannot be negative");
        if (string.IsNullOrWhiteSpace(displayName)) throw new DomainException("DisplayName is required");
        if (displayName.Trim().Length > 100) throw new DomainException("DisplayName must be at most 100 characters");
        if (country is not null && (country.Length != 2 || !country.All(char.IsLetter)))
            throw new DomainException("Country must be an ISO 3166-1 alpha-2 code");

        GuestId = guestId;
        DisplayName = displayName.Trim();
        Country = country?.ToUpperInvariant();
    }

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return GuestId;
        yield return DisplayName;
        yield return Country;
    }
}

/// <summary>Оцінка 1..5. У MongoDB зберігається як звичайне ціле число (власний BSON-серіалізатор).</summary>
public sealed class Rating : ValueObject
{
    public const int Min = 1;
    public const int Max = 5;

    public int Value { get; }

    public Rating(int value)
    {
        if (value is < Min or > Max) throw new DomainException($"Rating must be between {Min} and {Max}");
        Value = value;
    }

    public static implicit operator int(Rating rating) => rating.Value;

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Value;
    }

    public override string ToString() => Value.ToString();
}

/// <summary>Знімок періоду проживання з сервісу Booking (stay у документі reviews) — не оновлюється.</summary>
public sealed class StayPeriod : ValueObject
{
    public DateTime CheckIn { get; }
    public DateTime CheckOut { get; }
    public int Nights => (CheckOut.Date - CheckIn.Date).Days;

    public StayPeriod(DateTime checkIn, DateTime checkOut)
    {
        if (checkOut.Date <= checkIn.Date) throw new DomainException("CheckOut must be later than CheckIn");
        CheckIn = DateTime.SpecifyKind(checkIn.Date, DateTimeKind.Utc);
        CheckOut = DateTime.SpecifyKind(checkOut.Date, DateTimeKind.Utc);
    }

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return CheckIn;
        yield return CheckOut;
    }
}
