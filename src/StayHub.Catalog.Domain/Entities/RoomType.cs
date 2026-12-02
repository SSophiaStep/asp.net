using StayHub.Catalog.Domain.Exceptions;

namespace StayHub.Catalog.Domain.Entities;

/// <summary>Тип номера (1:N від Hotel). Ціна задається в конструкторі й змінюється лише методом ChangePrice.</summary>
public class RoomType
{
    public static readonly IReadOnlyList<string> BedTypes = ["Single", "Double", "Twin", "King", "Bunk"];

    private readonly List<Room> _rooms = [];
    private readonly List<RoomTypeAmenity> _roomTypeAmenities = [];

    public int Id { get; private set; }
    public int HotelId { get; private set; }
    public Hotel Hotel { get; private set; } = null!;
    public string Name { get; private set; } = "";
    public byte Capacity { get; private set; }
    public decimal BasePrice { get; private set; }
    public decimal? AreaSqm { get; private set; }
    public string BedType { get; private set; } = "Double";
    public DateTime CreatedAt { get; private set; }
    public DateTime? UpdatedAt { get; private set; }
    public byte[] RowVersion { get; private set; } = [];

    public IReadOnlyCollection<Room> Rooms => _rooms;                                 // 1:N
    public IReadOnlyCollection<RoomTypeAmenity> RoomTypeAmenities => _roomTypeAmenities;      // M:N

    private RoomType() { }                                                             // для EF Core

    internal RoomType(Hotel hotel, string name, byte capacity, decimal basePrice, decimal? areaSqm, string bedType)
    {
        Hotel = hotel;
        HotelId = hotel.Id;
        if (string.IsNullOrWhiteSpace(name)) throw new DomainException("Room type name is required");
        if (capacity is < 1 or > 10) throw new DomainException("Capacity must be between 1 and 10");
        if (areaSqm is <= 0) throw new DomainException("Area must be positive");
        if (!BedTypes.Contains(bedType)) throw new DomainException($"Bed type must be one of: {string.Join(", ", BedTypes)}");

        Name = name.Trim();
        Capacity = capacity;
        AreaSqm = areaSqm;
        BedType = bedType;
        ChangePrice(basePrice);
        CreatedAt = DateTime.UtcNow;
        UpdatedAt = null;
    }

    /// <summary>Зміна ціни. Інваріант: ціна > 0 (дублює CHECK CK_RoomTypes_Price у БД).</summary>
    public void ChangePrice(decimal newPrice)
    {
        if (newPrice <= 0) throw new DomainException("Price must be positive");
        if (decimal.Round(newPrice, 2) != newPrice) throw new DomainException("Price must have at most 2 decimal places");
        BasePrice = newPrice;
        if (CreatedAt != default) UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>Додати фізичний номер. Номер має бути унікальним у межах типу (у готелі — перевіряє сервіс).</summary>
    public Room AddRoom(string roomNumber, short floor)
    {
        if (_rooms.Any(r => string.Equals(r.RoomNumber, roomNumber.Trim(), StringComparison.OrdinalIgnoreCase)))
            throw new DomainException($"Room {roomNumber} already exists for room type '{Name}'");

        var room = new Room(this, roomNumber, floor);
        _rooms.Add(room);
        return room;
    }

    /// <summary>Додати зручність (M:N через проміжну сутність з власними полями).</summary>
    public RoomTypeAmenity AddAmenity(Amenity amenity, bool isComplimentary, decimal? extraCharge)
    {
        if (_roomTypeAmenities.Any(a => a.AmenityId == amenity.Id))
            throw new DomainException($"Amenity '{amenity.Code}' is already assigned to room type '{Name}'");

        var link = new RoomTypeAmenity(this, amenity, isComplimentary, extraCharge);
        _roomTypeAmenities.Add(link);
        if (CreatedAt != default) UpdatedAt = DateTime.UtcNow;
        return link;
    }

    public void RemoveAmenity(int amenityId)
    {
        var link = _roomTypeAmenities.FirstOrDefault(a => a.AmenityId == amenityId)
                   ?? throw new DomainException($"Amenity {amenityId} is not assigned to room type '{Name}'");
        _roomTypeAmenities.Remove(link);
        if (CreatedAt != default) UpdatedAt = DateTime.UtcNow;
    }
}
