using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StayHub.Security;
using StayHub.Catalog.Bll.Abstractions;
using StayHub.Catalog.Bll.Dtos;

namespace StayHub.Catalog.Api.Controllers;

/// <summary>Довідник зручностей і LINQ-запити «багато до багатьох».</summary>
[ApiController]
[Route("api/amenities")]
[Authorize]
public class AmenitiesController(IAmenityService amenities) : ControllerBase
{
    /// <summary>Довідник (статичний сідінг HasData).</summary>
    [HttpGet]
    [RequirePermission(Permissions.ProductsRead)]
    [ProducesResponseType<IReadOnlyList<AmenityDto>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<AmenityDto>>> GetAll(CancellationToken ct)
        => Ok(await amenities.GetAllAsync(ct));

    /// <summary>Скільки типів номерів має кожну зручність (GROUP BY через проміжну сутність).</summary>
    [HttpGet("usage")]
    [RequirePermission(Permissions.ProductsRead)]
    [ProducesResponseType<IReadOnlyList<AmenityUsageDto>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<AmenityUsageDto>>> GetUsage(CancellationToken ct)
        => Ok(await amenities.GetUsageAsync(ct));

    /// <summary>Типи номерів, куди зручність додано з дати since (за замовчуванням — 30 днів).</summary>
    [HttpGet("{code}/recent-room-types")]
    [RequirePermission(Permissions.ProductsRead)]
    [ProducesResponseType<IReadOnlyList<RecentlyAddedRoomTypeDto>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyList<RecentlyAddedRoomTypeDto>>> GetRecentRoomTypes(string code,
        [FromQuery] DateTime? since, CancellationToken ct)
        => Ok(await amenities.GetRecentlyAddedAsync(code, since, ct));
}
