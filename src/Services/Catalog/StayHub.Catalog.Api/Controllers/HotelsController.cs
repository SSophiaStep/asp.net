using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StayHub.Security;
using StayHub.Catalog.Api.Infrastructure;
using StayHub.Catalog.Bll.Abstractions;
using StayHub.Catalog.Bll.Dtos;

namespace StayHub.Catalog.Api.Controllers;

/// <summary>Готелі. Контролер тонкий: валідація вхідних даних, виклик сервісу, HTTP-статус.</summary>
[ApiController]
[Route("api/hotels")]
[Authorize]
public class HotelsController(IHotelService hotels) : ControllerBase
{
    /// <summary>
    /// Готелі з пагінацією, фільтрацією та сортуванням (виконуються в SQL).
    /// Приклад: ?page=2&amp;pageSize=5&amp;minStars=4&amp;sortBy=rating&amp;sortDir=desc
    /// </summary>
    [HttpGet]
    [RequirePermission(Permissions.ProductsRead)]
    [ProducesResponseType<PagedResult<HotelDto>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<PagedResult<HotelDto>>> GetList([FromQuery] HotelQuery query,
        [FromServices] IValidator<HotelQuery> validator, CancellationToken ct)
    {
        if (await this.ValidateAsync(validator, query, ct) is { } invalid) return invalid;

        var page = await hotels.GetListAsync(query, ct);
        Response.AddPaginationHeaders(page);
        return Ok(page);
    }

    /// <summary>Картка готелю: деталі (1:1), типи номерів, номери, зручності — EAGER LOADING одним запитом.</summary>
    [HttpGet("{id:int}")]
    [RequirePermission(Permissions.ProductsRead)]
    [ProducesResponseType<HotelDetailsDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<HotelDetailsDto>> GetById(int id, CancellationToken ct)
        => Ok(await hotels.GetByIdAsync(id, ct));

    /// <summary>Створити готель. Повторний slug — 409.</summary>
    [HttpPost]
    [RequirePermission(Permissions.ProductsCreate)]
    [ProducesResponseType<HotelDetailsDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<HotelDetailsDto>> Create(CreateHotelDto input,
        [FromServices] IValidator<CreateHotelDto> validator, CancellationToken ct)
    {
        if (await this.ValidateAsync(validator, input, ct) is { } invalid) return invalid;

        var created = await hotels.CreateAsync(input, ct);
        return CreatedAtAction(nameof(GetById), new { id = created.Id }, created);
    }

    [HttpPut("{id:int}")]
    [RequirePermission(Permissions.ProductsUpdate)]
    [ProducesResponseType<HotelDetailsDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<HotelDetailsDto>> Update(int id, UpdateHotelDto input,
        [FromServices] IValidator<UpdateHotelDto> validator, CancellationToken ct)
    {
        if (await this.ValidateAsync(validator, input, ct) is { } invalid) return invalid;
        return Ok(await hotels.UpdateAsync(id, input, ct));
    }

    [HttpPost("{id:int}/publish")]
    [RequirePermission(Permissions.ProductsPublish)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Publish(int id, CancellationToken ct)
    {
        await hotels.PublishAsync(id, true, ct);
        return NoContent();
    }

    [HttpPost("{id:int}/unpublish")]
    [RequirePermission(Permissions.ProductsPublish)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Unpublish(int id, CancellationToken ct)
    {
        await hotels.PublishAsync(id, false, ct);
        return NoContent();
    }

    /// <summary>Видалити готель без типів номерів (інакше 409 — краще unpublish).</summary>
    [HttpDelete("{id:int}")]
    [RequirePermission(Permissions.ProductsDelete)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        await hotels.DeleteAsync(id, ct);
        return NoContent();
    }
}
