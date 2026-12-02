using System.Text.RegularExpressions;
using StayHub.Catalog.Domain.Exceptions;

namespace StayHub.Catalog.Domain.Entities;

/// <summary>
/// Готель — корінь агрегату Каталогу. Бізнес-правила реалізовано методами сутності,
/// а не відкритими setter-ами (як CatalogItem у Microsoft eShop).
/// </summary>
public class Hotel
{
    private readonly List<RoomType> _roomTypes = [];

    public int Id { get; private set; }
    public string Name { get; private set; } = "";
    public string Slug { get; private set; } = "";
    public string City { get; private set; } = "";
    public string Address { get; private set; } = "";
    public byte StarRating { get; private set; }

    /// <summary>Копія рейтингу з сервісу Reviews (оновлюється подіями — політика дублювання Лаб. 01).</summary>
    public decimal? AverageRating { get; private set; }
    public int ReviewsCount { get; private set; }

    public bool IsPublished { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime? UpdatedAt { get; private set; }
    public byte[] RowVersion { get; private set; } = [];

    public HotelDetail? Detail { get; private set; }                         // 1:1
    public IReadOnlyCollection<RoomType> RoomTypes => _roomTypes;            // 1:N

    private Hotel() { }                                                       // для EF Core

    public Hotel(string name, string slug, string city, string address, byte starRating)
    {
        Rename(name);
        SetSlug(slug);
        Relocate(city, address);
        ChangeStarRating(starRating);
        CreatedAt = DateTime.UtcNow;
        IsPublished = true;
    }

    public void Rename(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new DomainException("Hotel name is required");
        Name = name.Trim();
        Touch();
    }

    public void SetSlug(string slug)
    {
        if (string.IsNullOrWhiteSpace(slug) || !Regex.IsMatch(slug, "^[a-z0-9]+(-[a-z0-9]+)*$"))
            throw new DomainException("Slug must contain lowercase latin letters, digits and single hyphens");
        Slug = slug;
        Touch();
    }

    public void Relocate(string city, string address)
    {
        if (string.IsNullOrWhiteSpace(city)) throw new DomainException("City is required");
        if (string.IsNullOrWhiteSpace(address)) throw new DomainException("Address is required");
        City = city.Trim();
        Address = address.Trim();
        Touch();
    }

    public void ChangeStarRating(byte stars)
    {
        if (stars is < 1 or > 5) throw new DomainException("Star rating must be between 1 and 5");
        StarRating = stars;
        Touch();
    }

    public void Publish() { IsPublished = true; Touch(); }
    public void Unpublish() { IsPublished = false; Touch(); }

    /// <summary>Оновлення копії рейтингу (обробник події HotelRatingRecalculated з Reviews).</summary>
    public void ApplyRating(decimal? averageRating, int reviewsCount)
    {
        if (averageRating is < 1 or > 5) throw new DomainException("Average rating must be between 1 and 5");
        if (reviewsCount < 0) throw new DomainException("Reviews count cannot be negative");
        AverageRating = averageRating;
        ReviewsCount = reviewsCount;
        Touch();
    }

    public void SetDetail(string? description, TimeSpan checkInTime, TimeSpan checkOutTime,
        string? phone, string? email, decimal? latitude, decimal? longitude)
    {
        if (Detail is null)
            Detail = new HotelDetail(Id, description, checkInTime, checkOutTime, phone, email, latitude, longitude);
        else
            Detail.Update(description, checkInTime, checkOutTime, phone, email, latitude, longitude);
        Touch();
    }

    /// <summary>Додати тип номера. Назва має бути унікальною в межах готелю.</summary>
    public RoomType AddRoomType(string name, byte capacity, decimal basePrice, decimal? areaSqm, string bedType)
    {
        if (_roomTypes.Any(rt => string.Equals(rt.Name, name.Trim(), StringComparison.OrdinalIgnoreCase)))
            throw new DomainException($"Room type '{name}' already exists in hotel '{Name}'");

        var roomType = new RoomType(this, name, capacity, basePrice, areaSqm, bedType);
        _roomTypes.Add(roomType);
        Touch();
        return roomType;
    }

    private void Touch()
    {
        if (CreatedAt != default) UpdatedAt = DateTime.UtcNow;
    }
}
