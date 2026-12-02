using Microsoft.AspNetCore.Mvc;
using StayHub.Aggregator.Models;
using StayHub.Aggregator.Services;

namespace StayHub.Aggregator.Controllers;

/// <summary>Композитні запити: одна відповідь замість кількох звернень клієнта до різних сервісів.</summary>
[ApiController]
[Route("api/aggregator")]
public sealed class AggregatorController(AggregationService aggregation, AggregateCache cache) : ControllerBase
{
    /// <summary>
    /// Повна картка бронювання: бронювання (bookings-api), готелі (catalog-api), рейтинг і 3 свіжі відгуки (reviews-api).
    /// Якщо catalog-api або reviews-api недоступні — 200 з наявними даними й переліком warnings.
    /// Повна відповідь кешується в Redis на 30 с.
    /// </summary>
    [HttpGet("bookings/{id:long}/full")]
    [ProducesResponseType<BookingCardDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<BookingCardDto>> GetBookingCard(long id, CancellationToken ct)
        => await cache.GetOrAggregateAsync(AggregateCache.BookingCardKey(id),
                () => aggregation.GetBookingCardAsync(id, ct), r => r.Warnings.Count == 0, ct) is { } card
            ? Ok(card)
            : Problem(statusCode: 404, title: "Booking not found", detail: $"Booking {id} was not found in bookings-api");

    /// <summary>Огляд готелю: опис і типи номерів (catalog-api) + рейтинг і свіжі відгуки (reviews-api), паралельно.</summary>
    [HttpGet("hotels/{id:long}/overview")]
    [ProducesResponseType<HotelOverviewDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<HotelOverviewDto>> GetHotelOverview(long id, CancellationToken ct)
        => await cache.GetOrAggregateAsync(AggregateCache.HotelOverviewKey(id),
                () => aggregation.GetHotelOverviewAsync(id, ct), r => r.Warnings.Count == 0, ct) is { } overview
            ? Ok(overview)
            : Problem(statusCode: 404, title: "Hotel not found", detail: $"Hotel {id} was not found in catalog-api");
}
