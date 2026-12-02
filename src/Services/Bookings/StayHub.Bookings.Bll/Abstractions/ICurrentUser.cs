namespace StayHub.Bookings.Bll.Abstractions;

/// <summary>
/// Лаб. 09: поточний користувач із claims JWT — для бізнес-логіки (власні бронювання, аудит ChangedBy/UpdatedBy).
/// Реалізація з HttpContext — в Api; без HTTP (фонові обробники, тести) — <see cref="SystemCurrentUser"/>.
/// </summary>
public interface ICurrentUser
{
    /// <summary>sub (ідентифікатор користувача) або client_id сервісу.</summary>
    string? UserId { get; }
    /// <summary>Ім'я для аудиту (username / preferred_username / client_id).</summary>
    string Name { get; }
    string? Email { get; }
    /// <summary>Бачить і змінює всі бронювання (admin / manager / сервіс Client Credentials). Інакше — лише власні (за email гостя).</summary>
    bool CanAccessAllBookings { get; }
}

public sealed class SystemCurrentUser : ICurrentUser
{
    public string? UserId => null;
    public string Name => "system";
    public string? Email => null;
    public bool CanAccessAllBookings => true;
}
