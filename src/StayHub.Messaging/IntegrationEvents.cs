using System.Text.Json;
using System.Text.Json.Serialization;

namespace StayHub.Messaging;

/// <summary>
/// Базова інтеграційна подія: незмінний record, бізнес-факт у минулому часі.
/// EventId — для ідемпотентності споживачів, CorrelationId — для бізнес-трасування (Лаб. 05),
/// SchemaVersion — для еволюції контракту (поля лише додаються, не перейменовуються й не видаляються).
/// </summary>
public abstract record IntegrationEvent
{
    public Guid EventId { get; init; } = Guid.NewGuid();
    public DateTime OccurredAt { get; init; } = DateTime.UtcNow;
    public string? CorrelationId { get; init; }
    public int SchemaVersion { get; init; } = 1;

    /// <summary>Копія події з CorrelationId (with у базовому record зберігає похідний тип).</summary>
    public IntegrationEvent WithCorrelationId(string? correlationId) => this with { CorrelationId = correlationId };
}

/// <summary>
/// Каталог змінив базову ціну типу номера. Самодостатня: споживачеві не треба звертатися до Каталогу.
/// Bookings оновлює ціну в локальному довіднику Rooms (політика дублювання Лаб. 01), а знімки цін
/// в оформлених бронюваннях (BookingRooms.PricePerNight) НЕ змінює.
/// </summary>
public sealed record RoomTypePriceChangedEvent(
    long HotelId,
    string HotelName,
    int RoomTypeId,
    string RoomTypeName,
    decimal OldPrice,
    decimal NewPrice) : IntegrationEvent;

/// <summary>Каталог перейменував готель: Bookings оновлює HotelName у Rooms, Reviews — hotelName у відгуках і обговореннях.</summary>
public sealed record HotelRenamedEvent(
    long HotelId,
    string OldName,
    string NewName) : IntegrationEvent;

/// <summary>Єдиний формат повідомлень для publisher і consumer: camelCase, enum як рядки.</summary>
public static class MessagingJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };
}
