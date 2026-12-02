using FluentValidation;
using MediatR;
using StayHub.Reviews.Application.Common.Interfaces;
using StayHub.Reviews.Application.Common.Models;
using StayHub.Reviews.Application.Common.Validation;
using StayHub.Reviews.Domain.Entities;
using StayHub.Reviews.Domain.Exceptions;

namespace StayHub.Reviews.Application.Reviews.Queries;

// Обробники запитів НЕ звертаються до MongoDB напряму (Application не залежить від Infrastructure):
// вони викликають IReviewQueries, реалізація якого використовує проєкції та aggregation pipeline.

// ------------------------------------------------------------------ By id

public sealed record GetReviewByIdQuery(string Id) : IQuery<ReviewDto>;

public sealed class GetReviewByIdQueryValidator : AbstractValidator<GetReviewByIdQuery>
{
    public GetReviewByIdQueryValidator() => RuleFor(x => x.Id).MustBeObjectId();
}

public sealed class GetReviewByIdQueryHandler(IReviewQueries queries) : IRequestHandler<GetReviewByIdQuery, ReviewDto>
{
    public async Task<ReviewDto> Handle(GetReviewByIdQuery q, CancellationToken ct)
        => await queries.GetByIdAsync(q.Id, ct) ?? throw NotFoundException.For("Review", q.Id);
}

// ------------------------------------------------------------------ List (offset-пагінація, фільтри, сортування, $text)

public sealed record GetReviewsListQuery(
    long? HotelId = null,
    string? Status = "published",
    int? MinRating = null,
    string? Search = null,
    bool? WithPhotos = null,
    string SortBy = "newest",
    int Page = 1,
    int PageSize = 20) : IQuery<PagedResult<ReviewListItemDto>>;

public sealed class GetReviewsListQueryValidator : AbstractValidator<GetReviewsListQuery>
{
    public static readonly string[] SortFields = ["newest", "oldest", "rating", "helpful"];

    public GetReviewsListQueryValidator()
    {
        RuleFor(x => x.HotelId).GreaterThan(0).When(x => x.HotelId is not null);
        RuleFor(x => x.Status).MustBeEnum<GetReviewsListQuery, ReviewStatus>();
        RuleFor(x => x.MinRating).InclusiveBetween(1, 5).When(x => x.MinRating is not null);
        RuleFor(x => x.Search).MaximumLength(100);
        RuleFor(x => x.SortBy).Must(s => SortFields.Contains(s)).WithMessage($"SortBy must be one of: {string.Join(", ", SortFields)}");
        RuleFor(x => x.Page).GreaterThanOrEqualTo(1);
        RuleFor(x => x.PageSize).InclusiveBetween(1, 100);
    }
}

public sealed class GetReviewsListQueryHandler(IReviewQueries queries)
    : IRequestHandler<GetReviewsListQuery, PagedResult<ReviewListItemDto>>
{
    public Task<PagedResult<ReviewListItemDto>> Handle(GetReviewsListQuery q, CancellationToken ct)
        => queries.GetListAsync(new ReviewFilter(q.HotelId, q.Status, q.MinRating, q.Search, q.WithPhotos,
            q.SortBy, q.Page, Math.Clamp(q.PageSize, 1, 100)), ct);
}

// ------------------------------------------------------------------ Feed (курсорна пагінація)

public sealed record GetReviewsFeedQuery(long? HotelId, string? After, int PageSize = 20) : IQuery<CursorPage<ReviewListItemDto>>;

public sealed class GetReviewsFeedQueryValidator : AbstractValidator<GetReviewsFeedQuery>
{
    public GetReviewsFeedQueryValidator()
    {
        RuleFor(x => x.HotelId).GreaterThan(0).When(x => x.HotelId is not null);
        RuleFor(x => x.After).MustBeObjectIdIfPresent();
        RuleFor(x => x.PageSize).InclusiveBetween(1, 100);
    }
}

public sealed class GetReviewsFeedQueryHandler(IReviewQueries queries)
    : IRequestHandler<GetReviewsFeedQuery, CursorPage<ReviewListItemDto>>
{
    public Task<CursorPage<ReviewListItemDto>> Handle(GetReviewsFeedQuery q, CancellationToken ct)
        => queries.GetFeedAsync(q.HotelId, q.After, q.PageSize, ct);
}

// ------------------------------------------------------------------ Hotel rating (aggregation $group)

public sealed record GetHotelRatingQuery(long HotelId) : IQuery<HotelRatingDto>;

public sealed class GetHotelRatingQueryValidator : AbstractValidator<GetHotelRatingQuery>
{
    public GetHotelRatingQueryValidator() => RuleFor(x => x.HotelId).GreaterThan(0);
}

public sealed class GetHotelRatingQueryHandler(IReviewQueries queries) : IRequestHandler<GetHotelRatingQuery, HotelRatingDto>
{
    public async Task<HotelRatingDto> Handle(GetHotelRatingQuery q, CancellationToken ct)
        => await queries.GetHotelRatingAsync(q.HotelId, ct)
           ?? throw new NotFoundException($"Hotel {q.HotelId} has no published reviews");
}
