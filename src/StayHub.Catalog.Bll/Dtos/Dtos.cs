using System.ComponentModel.DataAnnotations;

namespace StayHub.Catalog.Bll.Dtos;

// =====================================================================
// DTO — лише дані. Прості правила — DataAnnotations (Required, StringLength, Range);
// складні — валідатори FluentValidation в окремих класах (папка Validators). Правила не дублюються.
// =====================================================================

// ------------------------------------------------------------------ Paging

/// <summary>
/// Сторінка результатів. Метадані дублюються в заголовках відповіді
/// X-Total-Count, X-Page, X-Page-Size, X-Total-Pages (зручно для кешування й клієнтів).
/// </summary>
public sealed record PagedResult<T>(IReadOnlyList<T> Items, int TotalCount, int Page, int PageSize)
{
    public int TotalPages => PageSize == 0 ? 0 : (int)Math.Ceiling(TotalCount / (double)PageSize);
    public bool HasNext => Page < TotalPages;
    public bool HasPrevious => Page > 1;
}

/// <summary>Параметри колекції готелів: page (з 1), pageSize (за замовчуванням 20, максимум 100), фільтри, сортування.</summary>
public sealed class HotelQuery
{
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 20;

    /// <summary>Пошук за назвою або містом (підрядок).</summary>
    [StringLength(100)] public string? Search { get; set; }
    [StringLength(100)] public string? City { get; set; }
    public byte? MinStars { get; set; }
    public decimal? MinRating { get; set; }

    /// <summary>true — лише опубліковані (за замовчуванням).</summary>
    public bool PublishedOnly { get; set; } = true;

    /// <summary>name | stars | rating | city | created</summary>
    public string SortBy { get; set; } = "name";

    /// <summary>asc | desc</summary>
    public string SortDir { get; set; } = "asc";
}

public sealed class RoomTypeQuery
{
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 20;
    public int? HotelId { get; set; }
    [StringLength(100)] public string? City { get; set; }
    public decimal? MinPrice { get; set; }
    public decimal? MaxPrice { get; set; }
    public byte? Guests { get; set; }

    /// <summary>Код зручності, напр. wifi — фільтр через проміжну сутність M:N.</summary>
    [StringLength(40)] public string? Amenity { get; set; }

    /// <summary>price | capacity | name | area</summary>
    public string SortBy { get; set; } = "price";
    public string SortDir { get; set; } = "asc";
}

// ------------------------------------------------------------------ Hotels

public class HotelDto
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Slug { get; set; } = "";
    public string City { get; set; } = "";
    public string Address { get; set; } = "";
    public byte StarRating { get; set; }
    public decimal? AverageRating { get; set; }
    public int ReviewsCount { get; set; }
    public bool IsPublished { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
}

public class HotelDetailDto
{
    public string? Description { get; set; }
    public TimeSpan CheckInTime { get; set; }
    public TimeSpan CheckOutTime { get; set; }
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public decimal? Latitude { get; set; }
    public decimal? Longitude { get; set; }
}

public class HotelDetailsDto : HotelDto
{
    public HotelDetailDto? Detail { get; set; }
    public List<RoomTypeDto> RoomTypes { get; set; } = [];
}

public class CreateHotelDto
{
    [Required, StringLength(200)] public string Name { get; set; } = "";
    [Required, StringLength(200)] public string Slug { get; set; } = "";
    [Required, StringLength(100)] public string City { get; set; } = "";
    [Required, StringLength(300)] public string Address { get; set; } = "";
    [Range(1, 5)] public byte StarRating { get; set; }
    public HotelDetailInputDto? Detail { get; set; }
}

public class UpdateHotelDto : CreateHotelDto
{
}

public class HotelDetailInputDto
{
    [StringLength(4000)] public string? Description { get; set; }
    public TimeSpan CheckInTime { get; set; } = new(14, 0, 0);
    public TimeSpan CheckOutTime { get; set; } = new(12, 0, 0);
    [Phone, StringLength(30)] public string? Phone { get; set; }
    [EmailAddress, StringLength(256)] public string? Email { get; set; }
    public decimal? Latitude { get; set; }
    public decimal? Longitude { get; set; }
}

// ------------------------------------------------------------------ Room types

public class RoomTypeDto
{
    public int Id { get; set; }
    public int HotelId { get; set; }
    public string HotelName { get; set; } = "";
    public string Name { get; set; } = "";
    public byte Capacity { get; set; }
    public decimal BasePrice { get; set; }
    public decimal? AreaSqm { get; set; }
    public string BedType { get; set; } = "";
    public List<RoomDto> Rooms { get; set; } = [];
    public List<RoomTypeAmenityDto> Amenities { get; set; } = [];
}

public class CreateRoomTypeDto
{
    [Required, StringLength(100)] public string Name { get; set; } = "";
    [Range(1, 10)] public byte Capacity { get; set; }
    public decimal BasePrice { get; set; }
    public decimal? AreaSqm { get; set; }
    [Required] public string BedType { get; set; } = "Double";
}

public class ChangePriceDto
{
    public decimal NewPrice { get; set; }
}

public class RoomDto
{
    public int Id { get; set; }
    public string RoomNumber { get; set; } = "";
    public short Floor { get; set; }
    public bool IsActive { get; set; }
}

public class CreateRoomDto
{
    [Required, StringLength(10)] public string RoomNumber { get; set; } = "";
    [Range(-2, 200)] public short Floor { get; set; } = 1;
}

// ------------------------------------------------------------------ Amenities (M:N)

public class AmenityDto
{
    public int Id { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string Category { get; set; } = "";
}

/// <summary>Зручність типу номера + власні поля проміжної сутності.</summary>
public class RoomTypeAmenityDto
{
    public int AmenityId { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public bool IsComplimentary { get; set; }
    public decimal? ExtraCharge { get; set; }
    public DateTime AddedAt { get; set; }
}

public class AddAmenityDto
{
    [Range(1, int.MaxValue)] public int AmenityId { get; set; }
    public bool IsComplimentary { get; set; } = true;
    public decimal? ExtraCharge { get; set; }
}

/// <summary>Результат LINQ-запиту M:N: тип номера, куди нещодавно додано зручність.</summary>
public class RecentlyAddedRoomTypeDto
{
    public int RoomTypeId { get; set; }
    public string RoomTypeName { get; set; } = "";
    public int HotelId { get; set; }
    public string HotelName { get; set; } = "";
    public string AmenityCode { get; set; } = "";
    public DateTime AddedAt { get; set; }
}

public class AmenityUsageDto
{
    public int AmenityId { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public int RoomTypesCount { get; set; }
    public DateTime? LastAddedAt { get; set; }
}
