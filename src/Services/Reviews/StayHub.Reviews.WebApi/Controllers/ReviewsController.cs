using StayHub.Security;
using Microsoft.AspNetCore.Mvc;
using StayHub.Reviews.Application.Common.Models;
using StayHub.Reviews.Application.Reviews.Commands;
using StayHub.Reviews.Application.Reviews.Queries;

namespace StayHub.Reviews.WebApi.Controllers;

public sealed record UpdateReviewRequest(int Rating, string Text, string? Title = null, string? TripType = null,
    string? Language = null, IReadOnlyDictionary<string, int>? SubRatings = null);

public sealed record AddCommentRequest(string Author, string Kind, string Text);

/// <summary>Відгуки: кожна операція — команда або запит MediatR.</summary>
[Route("api/reviews")]
public sealed class ReviewsController : ApiControllerBase
{
    /// <summary>Список з фільтрами, сортуванням і offset-пагінацією (aggregation pipeline: $match/$sort/$skip/$limit/$facet).</summary>
    /// <param name="search">Повнотекстовий пошук (text-індекс по title/text).</param>
    /// <param name="sortBy">newest | oldest | rating | helpful</param>
    /// <param name="status">published (за замовчуванням) | pending | hidden</param>
    [HttpGet]
    [RequirePermission(Permissions.ReviewsRead)]
    [ProducesResponseType<PagedResult<ReviewListItemDto>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<PagedResult<ReviewListItemDto>>> GetList(
        [FromQuery] long? hotelId, [FromQuery] string? status = "published", [FromQuery] int? minRating = null,
        [FromQuery] string? search = null, [FromQuery] bool? withPhotos = null, [FromQuery] string sortBy = "newest",
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        var result = await Mediator.Send(
            new GetReviewsListQuery(hotelId, status, minRating, search, withPhotos, sortBy, page, pageSize), ct);
        Response.Headers["X-Total-Count"] = result.TotalCount.ToString();
        return Ok(result);
    }

    /// <summary>Стрічка з КУРСОРНОЮ пагінацією: передайте nextCursor з попередньої відповіді в after.</summary>
    [HttpGet("feed")]
    [RequirePermission(Permissions.ReviewsRead)]
    [ProducesResponseType<CursorPage<ReviewListItemDto>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<CursorPage<ReviewListItemDto>>> GetFeed([FromQuery] long? hotelId,
        [FromQuery] string? after, [FromQuery] int pageSize = 20, CancellationToken ct = default)
        => Ok(await Mediator.Send(new GetReviewsFeedQuery(hotelId, after, pageSize), ct));

    /// <summary>Відгук за Id (рядок ObjectId). Версія документа — у заголовку ETag.</summary>
    [HttpGet("{id}")]
    [RequirePermission(Permissions.ReviewsRead)]
    [ProducesResponseType<ReviewDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ReviewDto>> GetById(string id, CancellationToken ct)
    {
        var review = await Mediator.Send(new GetReviewByIdQuery(id), ct);
        SetETag(review.Version);
        return Ok(review);
    }

    /// <summary>Створити відгук → 201 + Location; тіло — рядковий ObjectId. Повторний відгук гостя на готель — 400/409.</summary>
    [HttpPost]
    [RequirePermission(Permissions.ReviewsWrite)]
    [ProducesResponseType<CreatedResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<CreatedResponse>> Create(CreateReviewCommand command, CancellationToken ct)
    {
        // Лаб. 09: claims у бізнес-логіці — автор відгуку = користувач із токена (модератор може вказати іншого)
        var permissions = PermissionAuthorizationHandler.GetPermissions(User);
        if (!permissions.Contains(Permissions.ReviewsModerate)
            && (User.FindFirst("username") ?? User.FindFirst("preferred_username") ?? User.FindFirst("name")) is { } name)
            command = command with { AuthorName = name.Value };
        var id = await Mediator.Send(command, ct);
        return CreatedAtAction(nameof(GetById), new { id }, new CreatedResponse(id));
    }

    /// <summary>Редагувати. Заголовок If-Match: "версія" з ETag — інакше конфлікт версій не буде виявлено.</summary>
    [HttpPut("{id}")]
    [RequirePermission(Permissions.ReviewsWrite)]
    [ProducesResponseType<ReviewDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ReviewDto>> Update(string id, UpdateReviewRequest body, CancellationToken ct)
    {
        var review = await Mediator.Send(new UpdateReviewCommand(id, ReadIfMatch(), body.Rating, body.Text, body.Title,
            body.TripType, body.Language, body.SubRatings), ct);
        SetETag(review.Version);
        return Ok(review);
    }

    [HttpDelete("{id}")]
    [RequirePermission(Permissions.ReviewsModerate)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Delete(string id, CancellationToken ct)
    {
        await Mediator.Send(new DeleteReviewCommand(id, ReadIfMatch()), ct);
        return NoContent();
    }

    /// <summary>Додати коментар (вкладений масив comments). kind: guest | hotelReply | moderator.</summary>
    [HttpPost("{id}/comments")]
    [RequirePermission(Permissions.ReviewsWrite)]
    [ProducesResponseType<CommentDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<CommentDto>> AddComment(string id, AddCommentRequest body, CancellationToken ct)
    {
        var comment = await Mediator.Send(new AddCommentCommand(id, body.Author, body.Kind, body.Text), ct);
        return CreatedAtAction(nameof(GetById), new { id }, comment);
    }

    [HttpDelete("{id}/comments/{commentId}")]
    [RequirePermission(Permissions.ReviewsModerate)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RemoveComment(string id, string commentId, CancellationToken ct)
    {
        await Mediator.Send(new RemoveCommentCommand(id, commentId), ct);
        return NoContent();
    }

    /// <summary>Модерація: опублікувати.</summary>
    [HttpPost("{id}/publish")]
    [RequirePermission(Permissions.ReviewsModerate)]
    [ProducesResponseType<ReviewDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ReviewDto>> Publish(string id, CancellationToken ct)
        => Ok(await Mediator.Send(new ModerateReviewCommand(id, "publish", ReadIfMatch()), ct));

    /// <summary>Модерація: приховати.</summary>
    [HttpPost("{id}/hide")]
    [RequirePermission(Permissions.ReviewsModerate)]
    [ProducesResponseType<ReviewDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ReviewDto>> Hide(string id, CancellationToken ct)
        => Ok(await Mediator.Send(new ModerateReviewCommand(id, "hide", ReadIfMatch()), ct));

    /// <summary>Голос «корисно». Повертає нову кількість голосів.</summary>
    [HttpPost("{id}/helpful")]
    [RequirePermission(Permissions.ReviewsWrite)]
    [ProducesResponseType<int>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<int>> MarkHelpful(string id, CancellationToken ct)
        => Ok(await Mediator.Send(new MarkReviewHelpfulCommand(id), ct));
}
