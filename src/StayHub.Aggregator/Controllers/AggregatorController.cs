using StayHub.Security;
using Microsoft.AspNetCore.Mvc;
using StayHub.Aggregator.Models;
using StayHub.Aggregator.Services;

namespace StayHub.Aggregator.Controllers;

/// <summary>Композитні запити: одна відповідь замість кількох звернень клієнта до різних сервісів.</summary>
[ApiController]
[Route("api/aggregator")]
[Microsoft.AspNetCore.Authorization.Authorize]
public sealed class AggregatorController(AggregationService aggregation, AggregateCache cache, AggregatorMetrics metrics) : ControllerBase
{
    /// <summary>
    /// Повна картка бронювання: бронювання (bookings-api), готелі (catalog-api), рейтинг і 3 свіжі відгуки (reviews-api).
    /// Якщо catalog-api або reviews-api недоступні — 200 з наявними даними й переліком warnings.
    /// Повна відповідь кешується в Redis на 30 с.
    /// </summary>
    [HttpGet("bookings/{id:long}/full")]
    [RequirePermission(Permissions.OrdersRead)]
    [ProducesResponseType<BookingCardDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<BookingCardDto>> GetBookingCard(long id, CancellationToken ct)
        => await metrics.MeasureAsync("booking_card",
                () => cache.GetOrAggregateAsync(AggregateCache.BookingCardKey(id),
                    () => aggregation.GetBookingCardAsync(id, ct), r => r.Warnings.Count == 0, ct),
                r => Classify(r.Sources)) is { } card
            ? Ok(card)
            : Problem(statusCode: 404, title: "Booking not found", detail: $"Booking {id} was not found in bookings-api");

    /// <summary>Огляд готелю: опис і типи номерів (catalog-api) + рейтинг і свіжі відгуки (reviews-api), паралельно.</summary>
    [HttpGet("hotels/{id:long}/overview")]
    [RequirePermission(Permissions.ProductsRead)]
    [ProducesResponseType<HotelOverviewDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<HotelOverviewDto>> GetHotelOverview(long id, CancellationToken ct)
        => await metrics.MeasureAsync("hotel_overview",
                () => cache.GetOrAggregateAsync(AggregateCache.HotelOverviewKey(id),
                    () => aggregation.GetHotelOverviewAsync(id, ct), r => r.Warnings.Count == 0, ct),
                r => Classify(r.Sources)) is { } overview
            ? Ok(overview)
            : Problem(statusCode: 404, title: "Hotel not found", detail: $"Hotel {id} was not found in catalog-api");

    private static (string Result, IEnumerable<string> Unavailable) Classify(IReadOnlyDictionary<string, string> sources)
    {
        var unavailable = sources.Where(p => p.Value != "ok").Select(p => p.Key).ToList();
        return (unavailable.Count == 0 ? "complete" : "partial", unavailable);
    }
}
