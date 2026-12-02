using System.Net;
using StayHub.Aggregator.Models;

namespace StayHub.Aggregator.Clients;

// ---------------------------------------------------------------------------------------------
// Typed HttpClients: по одному на мікросервіс. BaseAddress — логічне ім'я ресурсу AppHost
// ("https+http://catalog-api"): реальну адресу підставляє service discovery. CorrelationId,
// resilience та трасування додаються автоматично (ConfigureHttpClientDefaults у ServiceDefaults).
// ---------------------------------------------------------------------------------------------

public static class ServiceNames
{
    public const string Bookings = "bookings-api";
    public const string Catalog = "catalog-api";
    public const string Reviews = "reviews-api";
}

/// <summary>Спільна логіка: 404 → null, інші коди помилок → HttpRequestException (обробляє агрегатор).</summary>
public abstract class ServiceClient(HttpClient http, ILogger logger, string serviceName)
{
    public string ServiceName => serviceName;

    protected async Task<T?> GetAsync<T>(string url, CancellationToken ct) where T : class
    {
        logger.LogInformation("Calling {Service} GET {Url}", serviceName, url);
        var started = System.Diagnostics.Stopwatch.GetTimestamp();

        using var response = await http.GetAsync(url, ct);
        var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        logger.LogInformation("{Service} responded {StatusCode} in {ElapsedMs:0} ms", serviceName, (int)response.StatusCode, elapsed);

        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"{serviceName} returned {(int)response.StatusCode} for {url}", null, response.StatusCode);

        return await response.Content.ReadFromJsonAsync<T>(cancellationToken: ct);
    }
}

public sealed class BookingsClient(HttpClient http, ILogger<BookingsClient> logger)
    : ServiceClient(http, logger, ServiceNames.Bookings)
{
    public Task<BookingResponse?> GetBookingAsync(long id, CancellationToken ct)
        => GetAsync<BookingResponse>($"/api/bookings/{id}", ct);

    public Task<RoomResponse?> GetRoomAsync(long roomId, CancellationToken ct)
        => GetAsync<RoomResponse>($"/api/rooms/{roomId}", ct);
}

public sealed class CatalogClient(HttpClient http, ILogger<CatalogClient> logger)
    : ServiceClient(http, logger, ServiceNames.Catalog)
{
    public Task<HotelResponse?> GetHotelAsync(long hotelId, CancellationToken ct)
        => GetAsync<HotelResponse>($"/api/hotels/{hotelId}", ct);
}

public sealed class ReviewsClient(HttpClient http, ILogger<ReviewsClient> logger)
    : ServiceClient(http, logger, ServiceNames.Reviews)
{
    public Task<HotelRatingResponse?> GetHotelRatingAsync(long hotelId, CancellationToken ct)
        => GetAsync<HotelRatingResponse>($"/api/hotels/{hotelId}/rating", ct);

    public Task<ReviewsPageResponse?> GetLatestReviewsAsync(long hotelId, int count, CancellationToken ct)
        => GetAsync<ReviewsPageResponse>($"/api/reviews?hotelId={hotelId}&sortBy=newest&page=1&pageSize={count}", ct);
}
