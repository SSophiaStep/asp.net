using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StayHub.Security;
using StayHub.Catalog.Api.Infrastructure;
using StayHub.Catalog.Bll.Abstractions;
using StayHub.Catalog.Bll.Dtos;

namespace StayHub.Catalog.Api.Controllers;

/// <summary>Типи номерів, ціни, номери та зручності (M:N).</summary>
[ApiController]
[Authorize]
public class RoomTypesController(IRoomTypeService roomTypes) : ControllerBase
{
    /// <summary>
    /// Пошук типів номерів (друга специфікація): ?city=Львів&amp;minPrice=1000&amp;maxPrice=3000&amp;guests=2&amp;amenity=wifi&amp;sortBy=price
    /// </summary>
    [HttpGet("api/room-types")]
    [RequirePermission(Permissions.ProductsRead)]
    [ProducesResponseType<PagedResult<RoomTypeDto>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<PagedResult<RoomTypeDto>>> GetList([FromQuery] RoomTypeQuery query,
        [FromServices] IValidator<RoomTypeQuery> validator, CancellationToken ct)
    {
        if (await this.ValidateAsync(validator, query, ct) is { } invalid) return invalid;

        var page = await roomTypes.GetListAsync(query, ct);
        Response.AddPaginationHeaders(page);
        return Ok(page);
    }

    /// <summary>Тип номера зі зручностями — EXPLICIT LOADING (два запити).</summary>
    [HttpGet("api/room-types/{id:int}")]
    [RequirePermission(Permissions.ProductsRead)]
    [ProducesResponseType<RoomTypeDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<RoomTypeDto>> GetById(int id, CancellationToken ct)
        => Ok(await roomTypes.GetByIdAsync(id, ct));

    /// <summary>Додати тип номера в готель. Дубль назви в готелі — 409.</summary>
    [HttpPost("api/hotels/{hotelId:int}/room-types")]
    [RequirePermission(Permissions.ProductsCreate)]
    [ProducesResponseType<RoomTypeDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<RoomTypeDto>> Create(int hotelId, CreateRoomTypeDto input,
        [FromServices] IValidator<CreateRoomTypeDto> validator, CancellationToken ct)
    {
        if (await this.ValidateAsync(validator, input, ct) is { } invalid) return invalid;

        var created = await roomTypes.CreateAsync(hotelId, input, ct);
        return CreatedAtAction(nameof(GetById), new { id = created.Id }, created);
    }

    /// <summary>Змінити ціну (бізнес-операція; інваріант «ціна &gt; 0» перевіряє сутність).</summary>
    [HttpPut("api/room-types/{id:int}/price")]
    [RequirePermission(Permissions.ProductsUpdate)]
    [ProducesResponseType<RoomTypeDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<RoomTypeDto>> ChangePrice(int id, ChangePriceDto input,
        [FromServices] IValidator<ChangePriceDto> validator, CancellationToken ct)
    {
        if (await this.ValidateAsync(validator, input, ct) is { } invalid) return invalid;
        return Ok(await roomTypes.ChangePriceAsync(id, input, ct));
    }

    /// <summary>Додати зручність (рядок у проміжній таблиці M:N з AddedAt). Повторно — 409.</summary>
    [HttpPost("api/room-types/{id:int}/amenities")]
    [RequirePermission(Permissions.ProductsUpdate)]
    [ProducesResponseType<RoomTypeDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<RoomTypeDto>> AddAmenity(int id, AddAmenityDto input,
        [FromServices] IValidator<AddAmenityDto> validator, CancellationToken ct)
    {
        if (await this.ValidateAsync(validator, input, ct) is { } invalid) return invalid;
        return Ok(await roomTypes.AddAmenityAsync(id, input, ct));
    }

    [HttpDelete("api/room-types/{id:int}/amenities/{amenityId:int}")]
    [RequirePermission(Permissions.ProductsUpdate)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RemoveAmenity(int id, int amenityId, CancellationToken ct)
    {
        await roomTypes.RemoveAmenityAsync(id, amenityId, ct);
        return NoContent();
    }

    /// <summary>Додати фізичний номер. Номер, що вже є в готелі, — 409.</summary>
    [HttpPost("api/room-types/{id:int}/rooms")]
    [RequirePermission(Permissions.ProductsCreate)]
    [ProducesResponseType<RoomDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<RoomDto>> AddRoom(int id, CreateRoomDto input, CancellationToken ct)
    {
        var room = await roomTypes.AddRoomAsync(id, input, ct);
        return CreatedAtAction(nameof(GetById), new { id }, room);
    }

    [HttpPost("api/room-types/{id:int}/rooms/{roomId:int}/deactivate")]
    [RequirePermission(Permissions.ProductsUpdate)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> DeactivateRoom(int id, int roomId, CancellationToken ct)
    {
        await roomTypes.SetRoomActiveAsync(id, roomId, false, ct);
        return NoContent();
    }

    [HttpPost("api/room-types/{id:int}/rooms/{roomId:int}/activate")]
    [RequirePermission(Permissions.ProductsUpdate)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ActivateRoom(int id, int roomId, CancellationToken ct)
    {
        await roomTypes.SetRoomActiveAsync(id, roomId, true, ct);
        return NoContent();
    }
}
