using MediatR;
using Microsoft.AspNetCore.Mvc;
using StayHub.Reviews.Domain.Exceptions;

namespace StayHub.Reviews.WebApi.Controllers;

/// <summary>
/// Базовий контролер з доступом до ISender (MediatR). Контролери лише передають команди й запити в MediatR —
/// без бізнес-логіки і без доступу до MongoDB.
/// </summary>
[ApiController]
[Microsoft.AspNetCore.Authorization.Authorize]            // Лаб. 09: усі endpoints — лише з валідним JWT; доступ — [RequirePermission]
public abstract class ApiControllerBase : ControllerBase
{
    private ISender? _mediator;

    protected ISender Mediator => _mediator ??= HttpContext.RequestServices.GetRequiredService<ISender>();

    /// <summary>ETag = "версія документа" (optimistic concurrency).</summary>
    protected void SetETag(int version) => Response.Headers.ETag = $"\"{version}\"";

    /// <summary>If-Match: "3" або W/"3" → 3. Некоректне значення — 400.</summary>
    protected int? ReadIfMatch()
    {
        var raw = Request.Headers.IfMatch.ToString();
        if (string.IsNullOrWhiteSpace(raw) || raw == "*") return null;
        var value = raw.Trim();
        if (value.StartsWith("W/", StringComparison.Ordinal)) value = value[2..];
        value = value.Trim('"');
        return int.TryParse(value, out var version) && version >= 0
            ? version
            : throw new DomainException("If-Match must contain the document version from ETag, e.g. \"3\"");
    }
}

/// <summary>Відповідь 201 Created: JSON з ідентифікатором (ObjectId як рядок).</summary>
public sealed record CreatedResponse(string Id);
