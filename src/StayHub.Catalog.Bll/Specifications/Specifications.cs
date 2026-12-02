using Ardalis.Specification;
using StayHub.Catalog.Bll.Dtos;
using StayHub.Catalog.Domain.Entities;

namespace StayHub.Catalog.Bll.Specifications;

/// <summary>
/// Специфікація вибірки готелів: критерії (Where), сортування (OrderBy) і пагінація (Skip/Take).
/// Не залежить від EF Core — репозиторій інтерпретує її через WithSpecification() в ОДИН SQL-запит.
/// Для підрахунку totalCount та сама специфікація застосовується лише з критеріями (без Skip/Take).
/// </summary>
public sealed class HotelsFilterSpec : Specification<Hotel>
{
    public HotelsFilterSpec(HotelQuery q, int pageSize)
    {
        Query.AsNoTracking();

        if (q.PublishedOnly)
            Query.Where(h => h.IsPublished);
        if (!string.IsNullOrWhiteSpace(q.Search))
        {
            var term = q.Search.Trim();
            Query.Where(h => h.Name.Contains(term) || h.City.Contains(term));
        }
        if (!string.IsNullOrWhiteSpace(q.City))
        {
            var city = q.City.Trim();
            Query.Where(h => h.City == city);
        }
        if (q.MinStars is not null)
            Query.Where(h => h.StarRating >= q.MinStars);
        if (q.MinRating is not null)
            Query.Where(h => h.AverageRating >= q.MinRating);

        var desc = q.SortDir.Equals("desc", StringComparison.OrdinalIgnoreCase);
        // лише дозволені поля сортування; Id — стабільний другий ключ для коректної пагінації
        _ = (q.SortBy.ToLowerInvariant(), desc) switch
        {
            ("stars", false) => Query.OrderBy(h => h.StarRating).ThenBy(h => h.Id),
            ("stars", true) => Query.OrderByDescending(h => h.StarRating).ThenBy(h => h.Id),
            ("rating", false) => Query.OrderBy(h => h.AverageRating).ThenBy(h => h.Id),
            ("rating", true) => Query.OrderByDescending(h => h.AverageRating).ThenBy(h => h.Id),
            ("city", false) => Query.OrderBy(h => h.City).ThenBy(h => h.Id),
            ("city", true) => Query.OrderByDescending(h => h.City).ThenBy(h => h.Id),
            ("created", false) => Query.OrderBy(h => h.CreatedAt).ThenBy(h => h.Id),
            ("created", true) => Query.OrderByDescending(h => h.CreatedAt).ThenBy(h => h.Id),
            (_, true) => Query.OrderByDescending(h => h.Name).ThenBy(h => h.Id),
            _ => Query.OrderBy(h => h.Name).ThenBy(h => h.Id)
        };

        Query.Skip((q.Page - 1) * pageSize).Take(pageSize);
    }
}

/// <summary>
/// ДРУГА специфікація з іншими критеріями (ціна, місткість, зручність через M:N, Include готелю) —
/// працює через той самий WithSpecification() без змін у репозиторії.
/// </summary>
public sealed class RoomTypesFilterSpec : Specification<RoomType>
{
    public RoomTypesFilterSpec(RoomTypeQuery q, int pageSize)
    {
        Query.AsNoTracking();
        Query.Include(rt => rt.Hotel);

        Query.Where(rt => rt.Hotel.IsPublished);
        if (q.HotelId is not null)
            Query.Where(rt => rt.HotelId == q.HotelId);
        if (!string.IsNullOrWhiteSpace(q.City))
        {
            var city = q.City.Trim();
            Query.Where(rt => rt.Hotel.City == city);
        }
        if (q.MinPrice is not null)
            Query.Where(rt => rt.BasePrice >= q.MinPrice);
        if (q.MaxPrice is not null)
            Query.Where(rt => rt.BasePrice <= q.MaxPrice);
        if (q.Guests is not null)
            Query.Where(rt => rt.Capacity >= q.Guests);
        if (!string.IsNullOrWhiteSpace(q.Amenity))
        {
            var code = q.Amenity.Trim().ToLowerInvariant();
            Query.Where(rt => rt.RoomTypeAmenities.Any(a => a.Amenity.Code == code));   // EXISTS через проміжну таблицю
        }

        var desc = q.SortDir.Equals("desc", StringComparison.OrdinalIgnoreCase);
        _ = (q.SortBy.ToLowerInvariant(), desc) switch
        {
            ("capacity", false) => Query.OrderBy(rt => rt.Capacity).ThenBy(rt => rt.Id),
            ("capacity", true) => Query.OrderByDescending(rt => rt.Capacity).ThenBy(rt => rt.Id),
            ("name", false) => Query.OrderBy(rt => rt.Name).ThenBy(rt => rt.Id),
            ("name", true) => Query.OrderByDescending(rt => rt.Name).ThenBy(rt => rt.Id),
            ("area", false) => Query.OrderBy(rt => rt.AreaSqm).ThenBy(rt => rt.Id),
            ("area", true) => Query.OrderByDescending(rt => rt.AreaSqm).ThenBy(rt => rt.Id),
            (_, true) => Query.OrderByDescending(rt => rt.BasePrice).ThenBy(rt => rt.Id),
            _ => Query.OrderBy(rt => rt.BasePrice).ThenBy(rt => rt.Id)
        };

        Query.Skip((q.Page - 1) * pageSize).Take(pageSize);
    }
}
