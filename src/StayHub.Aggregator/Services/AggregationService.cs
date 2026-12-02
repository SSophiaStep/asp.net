using System.Collections.Concurrent;
using System.Diagnostics;
using Grpc.Core;
using StayHub.Aggregator.Clients;
using StayHub.Aggregator.Models;

namespace StayHub.Aggregator.Services;

/// <summary>Обов'язкове джерело даних недоступне — агрегувати нічого (→ 503).</summary>
public sealed class UpstreamUnavailableException(string service, Exception inner)
    : Exception($"{service} is unavailable: {inner.Message}", inner)
{
    public string Service { get; } = service;
}

/// <summary>
/// Aggregator Pattern (з Лаб. 06 — поверх gRPC). Незалежні виклики виконуються паралельно (Task.WhenAll, без .Result / WaitAll),
/// CancellationToken клієнта передається в усі вихідні запити. Недоступність необов'язкового сервісу
/// не «валить» відповідь: дані, що вдалося отримати, повертаються разом із переліком Warnings.
/// </summary>
public sealed class AggregationService(
    BookingsClient bookings, CatalogClient catalog, ReviewsClient reviews, ILogger<AggregationService> logger)
{
    public const int LatestReviewsCount = 3;
    private static readonly ActivitySource Source = new("StayHub.Aggregator");

    /// <summary>Картка бронювання: bookings-api → (номери) → паралельно catalog-api + reviews-api на кожен готель.</summary>
    public async Task<BookingCardDto?> GetBookingCardAsync(long bookingId, CancellationToken ct)
    {
        using var activity = Source.StartActivity("AggregateBookingCard");
        activity?.SetTag("booking.id", bookingId);
        var ctx = new AggregationContext();

        // 1) Бронювання обов'язкове: без нього агрегувати нічого
        BookingResponse? booking;
        try
        {
            booking = await bookings.GetBookingAsync(bookingId, ct);
        }
        catch (Exception ex) when (IsUpstreamFailure(ex, ct))
        {
            logger.LogError(ex, "{Service} is unavailable — booking {BookingId} cannot be aggregated", bookings.ServiceName, bookingId);
            throw new UpstreamUnavailableException(bookings.ServiceName, ex);
        }
        if (booking is null) return null;
        ctx.Ok(bookings.ServiceName);

        // 2) HotelId кожного номера — з довідника номерів bookings-api (один gRPC-виклик на всі номери)
        var roomIds = booking.Rooms.Select(r => r.RoomId).Distinct().ToList();
        var roomList = await SafeAsync(bookings, c => c.GetRoomsAsync(roomIds, ct), ctx, $"rooms of booking {bookingId}", ct);
        var rooms = (roomList ?? []).ToDictionary(r => r.Id);

        var hotelIds = rooms.Values.Select(r => r.HotelId).Distinct().ToList();

        // 3) Паралельно (Task.WhenAll): усі готелі одним викликом catalog-api + рейтинг і відгуки кожного готелю
        var hotelsTask = SafeAsync(catalog, c => c.GetHotelsAsync(hotelIds, ct), ctx, "hotels", ct);
        var ratingTasks = hotelIds.ToDictionary(id => id,
            id => SafeAsync(reviews, c => c.GetHotelRatingAsync(id, ct), ctx, $"rating of hotel {id}", ct));
        var latestTasks = hotelIds.ToDictionary(id => id,
            id => SafeAsync(reviews, c => c.GetLatestReviewsAsync(id, LatestReviewsCount, ct), ctx, $"reviews of hotel {id}", ct));
        await Task.WhenAll(ratingTasks.Values.Cast<Task>().Concat(latestTasks.Values).Append(hotelsTask));

        var catalogHotels = (await hotelsTask ?? []).ToDictionary(h => (long)h.Id);
        var hotelCards = hotelIds.Select(id => ToCard(id, catalogHotels.GetValueOrDefault(id),
            ratingTasks[id].Result, latestTasks[id].Result)).ToList();

        // 4) Узгодженість: готелі в картці мають належати саме цьому бронюванню
        var cards = new List<HotelCard>();
        foreach (var card in hotelCards)
        {
            var snapshotNames = booking.Rooms.Where(r => rooms.TryGetValue(r.RoomId, out var room) && room.HotelId == card.HotelId)
                .Select(r => r.HotelName).Distinct().ToList();
            if (snapshotNames.Count == 0)
            {
                ctx.Warn($"Hotel {card.HotelId} is not part of booking {booking.BookingNumber} and was skipped");
                continue;
            }
            if (card.City is not null && !snapshotNames.Contains(card.Name))
                ctx.Warn($"Hotel {card.HotelId} is named '{card.Name}' in catalog-api, booking snapshot: '{string.Join("', '", snapshotNames)}'");
            cards.Add(card);
        }

        var summary = new BookingSummary(
            booking.Id, booking.BookingNumber, booking.GuestId,
            DateOnly.FromDateTime(booking.CheckInDate), DateOnly.FromDateTime(booking.CheckOutDate), booking.Nights,
            booking.Status, booking.TotalAmount, booking.PaidAmount, booking.AmountDue, booking.Currency,
            booking.Rooms.Select(r => new BookedRoom(r.RoomId, rooms.TryGetValue(r.RoomId, out var room) ? room.HotelId : null,
                r.HotelName, r.RoomNumber, r.RoomTypeName, r.PricePerNight, r.LineTotal)).ToList());

        activity?.SetTag("aggregator.hotels", cards.Count);
        activity?.SetTag("aggregator.warnings", ctx.Warnings.Count);
        logger.LogInformation("Booking card {BookingId} aggregated: {HotelsCount} hotel(s), {WarningsCount} warning(s)",
            bookingId, cards.Count, ctx.Warnings.Count);

        return new BookingCardDto(summary, cards, ctx.Warnings.ToList(), ctx.Sources);
    }

    /// <summary>Огляд готелю: три незалежні виклики одночасно (catalog — обов'язковий).</summary>
    public async Task<HotelOverviewDto?> GetHotelOverviewAsync(long hotelId, CancellationToken ct)
    {
        using var activity = Source.StartActivity("AggregateHotelOverview");
        activity?.SetTag("hotel.id", hotelId);
        var ctx = new AggregationContext();

        var hotelTask = catalog.GetHotelAsync(hotelId, ct);
        var ratingTask = SafeAsync(reviews, c => c.GetHotelRatingAsync(hotelId, ct), ctx, $"rating of hotel {hotelId}", ct);
        var latestTask = SafeAsync(reviews, c => c.GetLatestReviewsAsync(hotelId, LatestReviewsCount, ct), ctx, $"reviews of hotel {hotelId}", ct);

        try
        {
            await Task.WhenAll(hotelTask, ratingTask, latestTask);
        }
        catch (Exception ex) when (IsUpstreamFailure(ex, ct))
        {
            logger.LogError(ex, "{Service} is unavailable — hotel {HotelId} overview cannot be aggregated", catalog.ServiceName, hotelId);
            throw new UpstreamUnavailableException(catalog.ServiceName, ex);
        }

        var hotel = await hotelTask;
        if (hotel is null) return null;
        ctx.Ok(catalog.ServiceName);

        var card = ToCard(hotelId, hotel, await ratingTask, await latestTask);
        return new HotelOverviewDto(card, hotel.RoomTypes ?? [], ctx.Warnings.ToList(), ctx.Sources);
    }

    private static HotelCard ToCard(long hotelId, HotelResponse? hotel, HotelRatingResponse? rating, ReviewsPageResponse? latest)
        => new(hotelId,
            hotel?.Name ?? $"Hotel #{hotelId}",
            hotel?.City, hotel?.Address, hotel?.StarRating,
            rating is null ? null : new RatingSummary(rating.AverageRating, rating.ReviewsCount,
                rating.SubRatingsAverage is { Count: > 0 } sub ? sub : null),
            latest?.Items.Where(r => r.HotelId == hotelId)                    // узгодженість: лише відгуки цього готелю
                .Select(r => new ReviewSnippet(r.Id, r.AuthorName, r.Rating, r.Title, r.Text, r.CreatedAt)).ToList());

    /// <summary>Виклик необов'язкового джерела: помилка → null + попередження, а не виняток.</summary>
    private async Task<T?> SafeAsync<TClient, T>(TClient client, Func<TClient, Task<T?>> call, AggregationContext ctx,
        string what, CancellationToken ct) where TClient : ServiceClient where T : class
    {
        try
        {
            var result = await call(client);
            ctx.Ok(client.ServiceName);
            return result;
        }
        catch (RpcException ex) when (ex.StatusCode is StatusCode.Unavailable or StatusCode.DeadlineExceeded)
        {
            // сервіс зупинено / не відповів у межах дедлайну → часткова відповідь з попередженням
            logger.LogWarning("{Service} is unavailable while loading {What}: gRPC {GrpcStatus} {Detail}",
                client.ServiceName, what, ex.StatusCode, ex.Status.Detail);
            ctx.Fail(client.ServiceName);
            return null;
        }
        catch (Exception ex) when (IsUpstreamFailure(ex, ct))
        {
            // інші збої (Internal, відкритий circuit breaker, мережа) — теж не «валять» агрегацію
            logger.LogWarning(ex, "{Service} failed while loading {What}: {Reason}", client.ServiceName, what, ex.Message);
            ctx.Fail(client.ServiceName);
            return null;
        }
    }

    /// <summary>Мережеві помилки, таймаути, відкритий circuit breaker, 5xx — але не скасування самим клієнтом.</summary>
    private static bool IsUpstreamFailure(Exception ex, CancellationToken ct)
        => !ct.IsCancellationRequested || ex is not (OperationCanceledException or RpcException { StatusCode: StatusCode.Cancelled });

    /// <summary>Потокобезпечний збір стану джерел і попереджень (виклики йдуть паралельно).</summary>
    private sealed class AggregationContext
    {
        private readonly ConcurrentDictionary<string, string> _sources = new();
        private readonly ConcurrentQueue<string> _warnings = new();
        private readonly ConcurrentDictionary<string, bool> _reported = new();

        public IReadOnlyCollection<string> Warnings => _warnings;
        public IReadOnlyDictionary<string, string> Sources => new SortedDictionary<string, string>(_sources);

        public void Ok(string service) => _sources.TryAdd(service, "ok");     // "unavailable" не перезаписується

        public void Fail(string service)
        {
            _sources[service] = "unavailable";
            if (_reported.TryAdd(service, true))                                  // одне попередження на сервіс
                _warnings.Enqueue($"{service} is unavailable — related data is missing from the response");
        }

        public void Warn(string message) => _warnings.Enqueue(message);
    }
}
