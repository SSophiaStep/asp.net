namespace StayHub.Catalog.Bll.Caching;

/// <summary>
/// Час життя записів за типом даних. L1 (пам'ять процесу) завжди коротший за L2 (Redis):
/// інакше застаріла копія в пам'яті однієї репліки «переживе» оновлення, яке інші вже побачили в Redis.
/// </summary>
public sealed record CacheProfile(
    string Name,
    TimeSpan L1Absolute,
    TimeSpan? L1Sliding,
    TimeSpan L2Absolute,
    long Size = 1);

public static class CacheProfiles
{
    /// <summary>Картка готелю з типами номерів: читають постійно, змінюють рідко.</summary>
    public static readonly CacheProfile HotelDetails = new("hotel-details",
        L1Absolute: TimeSpan.FromMinutes(2), L1Sliding: TimeSpan.FromSeconds(45), L2Absolute: TimeSpan.FromMinutes(10));

    /// <summary>Сторінки списку готелів: інвалідуються разом через версію списків.</summary>
    public static readonly CacheProfile HotelList = new("hotel-list",
        L1Absolute: TimeSpan.FromSeconds(30), L1Sliding: null, L2Absolute: TimeSpan.FromMinutes(2), Size: 5);

    /// <summary>Тип номера з номерами й зручностями.</summary>
    public static readonly CacheProfile RoomType = new("room-type",
        L1Absolute: TimeSpan.FromMinutes(1), L1Sliding: TimeSpan.FromSeconds(30), L2Absolute: TimeSpan.FromMinutes(5));

    /// <summary>Довідник зручностей: майже не змінюється (absolute expiration).</summary>
    public static readonly CacheProfile Amenities = new("amenities",
        L1Absolute: TimeSpan.FromMinutes(5), L1Sliding: null, L2Absolute: TimeSpan.FromHours(1), Size: 2);
}

/// <summary>Передбачувана схема ключів "catalog:{тип}:{id}" — легко знайти й інвалідувати.</summary>
public static class CacheKeys
{
    public const string Prefix = "catalog:";
    public static string Hotel(int id) => $"{Prefix}hotel:{id}";
    public static string RoomType(int id) => $"{Prefix}room-type:{id}";
    public const string Amenities = Prefix + "amenities:all";

    /// <summary>Ключ-версія для всіх сторінок списку готелів: зміна версії = масова інвалідація.</summary>
    public const string HotelListVersion = Prefix + "hotels:list-version";
    public static string HotelList(long version, string queryHash) => $"{Prefix}hotels:v{version}:{queryHash}";
}
