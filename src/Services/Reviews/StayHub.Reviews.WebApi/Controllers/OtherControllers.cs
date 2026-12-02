using Microsoft.AspNetCore.Mvc;
using StayHub.Reviews.Application.Common.Models;
using StayHub.Reviews.Application.Discussions.Commands;
using StayHub.Reviews.Application.Discussions.Queries;
using StayHub.Reviews.Application.Reviews.Commands;
using StayHub.Reviews.Application.Reviews.Queries;

namespace StayHub.Reviews.WebApi.Controllers;

public sealed record PostMessageRequest(long GuestId, string AuthorName, string Text, bool IsStaff = false, string? ReplyTo = null);

/// <summary>Обговорення (гібрид: прев'ю в discussions + повідомлення в messages).</summary>
[Route("api/discussions")]
public sealed class DiscussionsController : ApiControllerBase
{
    [HttpGet]
    [ProducesResponseType<PagedResult<DiscussionDto>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<PagedResult<DiscussionDto>>> GetList([FromQuery] long? hotelId, [FromQuery] string? tag,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
        => Ok(await Mediator.Send(new GetDiscussionsListQuery(hotelId, tag, page, pageSize), ct));

    [HttpGet("{id}")]
    [ProducesResponseType<DiscussionDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DiscussionDto>> GetById(string id, CancellationToken ct)
    {
        var discussion = await Mediator.Send(new GetDiscussionByIdQuery(id), ct);
        SetETag(discussion.Version);
        return Ok(discussion);
    }

    [HttpPost]
    [ProducesResponseType<CreatedResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<CreatedResponse>> Create(CreateDiscussionCommand command, CancellationToken ct)
    {
        var id = await Mediator.Send(command, ct);
        return CreatedAtAction(nameof(GetById), new { id }, new CreatedResponse(id));
    }

    /// <summary>Повідомлення гілки з курсорною пагінацією (after = nextCursor).</summary>
    [HttpGet("{id}/messages")]
    [ProducesResponseType<CursorPage<MessageDto>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<CursorPage<MessageDto>>> GetMessages(string id, [FromQuery] string? after,
        [FromQuery] int pageSize = 20, CancellationToken ct = default)
        => Ok(await Mediator.Send(new GetDiscussionMessagesQuery(id, after, pageSize), ct));

    /// <summary>Написати повідомлення: документ у messages + прев'ю й лічильник у discussions.</summary>
    [HttpPost("{id}/messages")]
    [ProducesResponseType<MessageDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<MessageDto>> PostMessage(string id, PostMessageRequest body, CancellationToken ct)
    {
        var message = await Mediator.Send(
            new PostMessageCommand(id, body.GuestId, body.AuthorName, body.Text, body.IsStaff, body.ReplyTo), ct);
        return CreatedAtAction(nameof(GetMessages), new { id }, message);
    }

    [HttpPost("{id}/close")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Close(string id, CancellationToken ct)
    {
        await Mediator.Send(new SetDiscussionStatusCommand(id, false, ReadIfMatch()), ct);
        return NoContent();
    }

    [HttpPost("{id}/reopen")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Reopen(string id, CancellationToken ct)
    {
        await Mediator.Send(new SetDiscussionStatusCommand(id, true, ReadIfMatch()), ct);
        return NoContent();
    }
}

/// <summary>Рейтинг готелю (aggregation pipeline $group) — джерело копії Hotels.AverageRating у Каталозі.</summary>
[Route("api/hotels")]
public sealed class HotelRatingsController : ApiControllerBase
{
    [HttpGet("{hotelId:long}/rating")]
    [ProducesResponseType<HotelRatingDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<HotelRatingDto>> GetRating(long hotelId, CancellationToken ct)
        => Ok(await Mediator.Send(new GetHotelRatingQuery(hotelId), ct));
}

public sealed record HotelRenamedEvent(long HotelId, string HotelName);

/// <summary>Інтеграційні події з інших сервісів (до появи шини повідомлень у Лаб. 08).</summary>
[Route("api/events")]
public sealed class EventsController : ApiControllerBase
{
    /// <summary>HotelRenamed з Каталогу → оновити денормалізоване hotelName у відгуках. Повертає кількість змінених документів.</summary>
    [HttpPost("hotel-renamed")]
    [ProducesResponseType<long>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<long>> HotelRenamed(HotelRenamedEvent body, CancellationToken ct)
        => Ok(await Mediator.Send(new RenameHotelInReviewsCommand(body.HotelId, body.HotelName), ct));
}
