using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StayHub.Security;
using StayHub.Bookings.Bll.Abstractions;
using StayHub.Bookings.Bll.Dtos;

namespace StayHub.Bookings.Api.Controllers;

/// <summary>Гості (CRUD). Дані зберігає репозиторій на чистому ADO.NET.</summary>
[ApiController]
[Route("api/guests")]
[Authorize]
[Produces("application/json")]
public class GuestsController(IGuestService guests) : ControllerBase
{
    /// <summary>Пошук гостей за іменем/email з пагінацією.</summary>
    [HttpGet]
    [RequirePermission(Permissions.OrdersRead)]
    [ProducesResponseType<PagedResultDto<GuestDto>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<PagedResultDto<GuestDto>>> Search(
        [FromQuery, StringLength(100)] string? search,
        [FromQuery, Range(1, int.MaxValue)] int page = 1,
        [FromQuery, Range(1, 100)] int pageSize = 20,
        CancellationToken ct = default)
        => Ok(await guests.SearchAsync(search, page, pageSize, ct));

    [HttpGet("{id:long}")]
    [RequirePermission(Permissions.OrdersRead)]
    [ProducesResponseType<GuestDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<GuestDto>> GetById(long id, CancellationToken ct)
        => Ok(await guests.GetByIdAsync(id, ct));

    [HttpPost]
    [RequirePermission(Permissions.OrdersCreate)]
    [ProducesResponseType<GuestDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<GuestDto>> Create(CreateGuestDto input, CancellationToken ct)
    {
        var created = await guests.CreateAsync(input, ct);
        return CreatedAtAction(nameof(GetById), new { id = created.Id }, created);
    }

    /// <summary>Оновити гостя. Передайте RowVersion з GET — інакше конкурентна зміна не буде виявлена.</summary>
    [HttpPut("{id:long}")]
    [RequirePermission(Permissions.OrdersUpdate)]
    [ProducesResponseType<GuestDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<GuestDto>> Update(long id, UpdateGuestDto input, CancellationToken ct)
        => Ok(await guests.UpdateAsync(id, input, ct));

    /// <summary>М'яке видалення.</summary>
    [HttpDelete("{id:long}")]
    [RequirePermission(Permissions.OrdersDelete)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        await guests.DeleteAsync(id, ct);
        return NoContent();
    }
}
