using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StayHub.Security;
using StayHub.Bookings.Bll.Abstractions;
using StayHub.Bookings.Bll.Dtos;

namespace StayHub.Bookings.Api.Controllers;

/// <summary>
/// Локальна копія довідника номерів з Каталогу. POST/DELETE імітують обробку
/// подій RoomCreated/RoomUpdated/RoomDeactivated (до появи шини подій у Лаб. 08).
/// </summary>
[ApiController]
[Route("api/rooms")]
[Authorize]
[Produces("application/json")]
public class RoomsController(IRoomService rooms) : ControllerBase
{
    /// <summary>Усі активні номери.</summary>
    [HttpGet]
    [RequirePermission(Permissions.OrdersRead)]
    [ProducesResponseType<IReadOnlyList<RoomDto>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<RoomDto>>> GetAll(CancellationToken ct)
        => Ok(await rooms.GetAllAsync(ct));

    [HttpGet("{id:long}")]
    [RequirePermission(Permissions.OrdersRead)]
    [ProducesResponseType<RoomDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<RoomDto>> GetById(long id, CancellationToken ct)
        => Ok(await rooms.GetByIdAsync(id, ct));

    /// <summary>Вільні номери на період для заданої кількості гостей.</summary>
    [HttpGet("available")]
    [RequirePermission(Permissions.OrdersRead)]
    [ProducesResponseType<IReadOnlyList<RoomDto>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<IReadOnlyList<RoomDto>>> GetAvailable([FromQuery] RoomAvailabilityQuery query,
        CancellationToken ct)
        => Ok(await rooms.GetAvailableAsync(query, ct));

    /// <summary>Створити/оновити копію номера (подія з Каталогу). 201 — новий, 200 — оновлений.</summary>
    [HttpPost]
    [RequirePermission(Permissions.OrdersUpdate)]
    [ProducesResponseType<RoomDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<RoomDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<RoomDto>> Upsert(UpsertRoomDto input, CancellationToken ct)
    {
        var (room, created) = await rooms.UpsertAsync(input, ct);
        return created ? CreatedAtAction(nameof(GetById), new { id = room.Id }, room) : Ok(room);
    }

    /// <summary>Деактивувати номер (номери з історією бронювань фізично не видаляються).</summary>
    [HttpDelete("{id:long}")]
    [RequirePermission(Permissions.OrdersDelete)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Deactivate(long id, CancellationToken ct)
    {
        await rooms.DeactivateAsync(id, ct);
        return NoContent();
    }
}
