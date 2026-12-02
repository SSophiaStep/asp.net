using StayHub.Catalog.Domain.Exceptions;

namespace StayHub.Catalog.Domain.Entities;

/// <summary>Деталі готелю — 1:1 з Hotel (PK є водночас FK).</summary>
public class HotelDetail
{
    public int HotelId { get; private set; }
    public string? Description { get; private set; }
    public TimeSpan CheckInTime { get; private set; } = new(14, 0, 0);
    public TimeSpan CheckOutTime { get; private set; } = new(12, 0, 0);
    public string? Phone { get; private set; }
    public string? Email { get; private set; }
    public decimal? Latitude { get; private set; }
    public decimal? Longitude { get; private set; }

    private HotelDetail() { }                                    // для EF Core

    internal HotelDetail(int hotelId, string? description, TimeSpan checkInTime, TimeSpan checkOutTime,
        string? phone, string? email, decimal? latitude, decimal? longitude)
    {
        HotelId = hotelId;
        Update(description, checkInTime, checkOutTime, phone, email, latitude, longitude);
    }

    internal void Update(string? description, TimeSpan checkInTime, TimeSpan checkOutTime,
        string? phone, string? email, decimal? latitude, decimal? longitude)
    {
        if (latitude is < -90 or > 90) throw new DomainException("Latitude must be between -90 and 90");
        if (longitude is < -180 or > 180) throw new DomainException("Longitude must be between -180 and 180");
        if (checkInTime < TimeSpan.Zero || checkInTime >= TimeSpan.FromDays(1)
            || checkOutTime < TimeSpan.Zero || checkOutTime >= TimeSpan.FromDays(1))
            throw new DomainException("Check-in/check-out time must be within a day");

        Description = description;
        CheckInTime = checkInTime;
        CheckOutTime = checkOutTime;
        Phone = phone;
        Email = email;
        Latitude = latitude;
        Longitude = longitude;
    }
}
