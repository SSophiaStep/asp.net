using StayHub.Catalog.Domain.Exceptions;

namespace StayHub.Catalog.Domain.Entities;

/// <summary>Фізичний номер (1:N від RoomType). Стан змінюється лише методами Activate/Deactivate.</summary>
public class Room
{
    public int Id { get; private set; }
    public int RoomTypeId { get; private set; }
    public RoomType RoomType { get; private set; } = null!;
    public string RoomNumber { get; private set; } = "";
    public short Floor { get; private set; }
    public bool IsActive { get; private set; } = true;
    public DateTime CreatedAt { get; private set; }

    private Room() { }                                          // для EF Core

    internal Room(RoomType roomType, string roomNumber, short floor)
    {
        if (string.IsNullOrWhiteSpace(roomNumber) || roomNumber.Trim().Length > 10)
            throw new DomainException("Room number is required (max 10 characters)");
        if (floor is < -2 or > 200) throw new DomainException("Floor must be between -2 and 200");

        RoomType = roomType;
        RoomTypeId = roomType.Id;
        RoomNumber = roomNumber.Trim();
        Floor = floor;
        IsActive = true;
        CreatedAt = DateTime.UtcNow;
    }

    public void Deactivate()
    {
        if (!IsActive) throw new DomainException($"Room {RoomNumber} is already inactive");
        IsActive = false;
    }

    public void Activate()
    {
        if (IsActive) throw new DomainException($"Room {RoomNumber} is already active");
        IsActive = true;
    }
}

/// <summary>Зручність (довідник; статичний сідінг HasData з фіксованими Id).</summary>
public class Amenity
{
    public static readonly IReadOnlyList<string> Categories = ["Room", "Bathroom", "Tech", "Food", "Wellness"];

    private readonly List<RoomTypeAmenity> _roomTypeAmenities = [];

    public int Id { get; private set; }
    public string Code { get; private set; } = "";
    public string Name { get; private set; } = "";
    public string Category { get; private set; } = "Room";

    public IReadOnlyCollection<RoomTypeAmenity> RoomTypeAmenities => _roomTypeAmenities;

    private Amenity() { }                                       // для EF Core

    public Amenity(int id, string code, string name, string category)
    {
        if (!Categories.Contains(category)) throw new DomainException($"Category must be one of: {string.Join(", ", Categories)}");
        Id = id;
        Code = code;
        Name = name;
        Category = category;
    }
}

/// <summary>
/// Проміжна сутність M:N RoomType ↔ Amenity з ВЛАСНИМИ полями (AddedAt, IsComplimentary, ExtraCharge).
/// Автоматичне M:N EF Core таких полів не дозволило б.
/// </summary>
public class RoomTypeAmenity
{
    public int RoomTypeId { get; private set; }
    public RoomType RoomType { get; private set; } = null!;
    public int AmenityId { get; private set; }
    public Amenity Amenity { get; private set; } = null!;
    public DateTime AddedAt { get; private set; }
    public bool IsComplimentary { get; private set; }
    public decimal? ExtraCharge { get; private set; }

    private RoomTypeAmenity() { }                               // для EF Core

    internal RoomTypeAmenity(RoomType roomType, Amenity amenity, bool isComplimentary, decimal? extraCharge)
    {
        // інваріант (дублює CHECK CK_RoomTypeAmenities_Charge): безкоштовна — без доплати, платна — доплата > 0
        if (isComplimentary && extraCharge is not null)
            throw new DomainException("Complimentary amenity cannot have an extra charge");
        if (!isComplimentary && extraCharge is not > 0)
            throw new DomainException("Paid amenity must have a positive extra charge");

        RoomType = roomType;
        RoomTypeId = roomType.Id;
        Amenity = amenity;
        AmenityId = amenity.Id;
        IsComplimentary = isComplimentary;
        ExtraCharge = extraCharge;
        AddedAt = DateTime.UtcNow;
    }
}
