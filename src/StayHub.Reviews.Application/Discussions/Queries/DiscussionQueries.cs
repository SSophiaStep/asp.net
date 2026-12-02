using FluentValidation;
using MediatR;
using StayHub.Reviews.Application.Common.Interfaces;
using StayHub.Reviews.Application.Common.Models;
using StayHub.Reviews.Application.Common.Validation;
using StayHub.Reviews.Domain.Exceptions;

namespace StayHub.Reviews.Application.Discussions.Queries;

public sealed record GetDiscussionByIdQuery(string Id) : IQuery<DiscussionDto>;

public sealed class GetDiscussionByIdQueryValidator : AbstractValidator<GetDiscussionByIdQuery>
{
    public GetDiscussionByIdQueryValidator() => RuleFor(x => x.Id).MustBeObjectId();
}

public sealed class GetDiscussionByIdQueryHandler(IDiscussionQueries queries) : IRequestHandler<GetDiscussionByIdQuery, DiscussionDto>
{
    public async Task<DiscussionDto> Handle(GetDiscussionByIdQuery q, CancellationToken ct)
        => await queries.GetByIdAsync(q.Id, ct) ?? throw NotFoundException.For("Discussion", q.Id);
}

public sealed record GetDiscussionsListQuery(long? HotelId, string? Tag, int Page = 1, int PageSize = 20)
    : IQuery<PagedResult<DiscussionDto>>;

public sealed class GetDiscussionsListQueryValidator : AbstractValidator<GetDiscussionsListQuery>
{
    public GetDiscussionsListQueryValidator()
    {
        RuleFor(x => x.HotelId).GreaterThan(0).When(x => x.HotelId is not null);
        RuleFor(x => x.Tag).MaximumLength(30);
        RuleFor(x => x.Page).GreaterThanOrEqualTo(1);
        RuleFor(x => x.PageSize).InclusiveBetween(1, 100);
    }
}

public sealed class GetDiscussionsListQueryHandler(IDiscussionQueries queries)
    : IRequestHandler<GetDiscussionsListQuery, PagedResult<DiscussionDto>>
{
    public Task<PagedResult<DiscussionDto>> Handle(GetDiscussionsListQuery q, CancellationToken ct)
        => queries.GetListAsync(q.HotelId, q.Tag?.Trim().ToLowerInvariant(), q.Page, q.PageSize, ct);
}

/// <summary>Повідомлення гілки — курсорна пагінація (після останнього отриманого _id).</summary>
public sealed record GetDiscussionMessagesQuery(string DiscussionId, string? After, int PageSize = 20)
    : IQuery<CursorPage<MessageDto>>;

public sealed class GetDiscussionMessagesQueryValidator : AbstractValidator<GetDiscussionMessagesQuery>
{
    public GetDiscussionMessagesQueryValidator()
    {
        RuleFor(x => x.DiscussionId).MustBeObjectId();
        RuleFor(x => x.After).MustBeObjectIdIfPresent();
        RuleFor(x => x.PageSize).InclusiveBetween(1, 100);
    }
}

public sealed class GetDiscussionMessagesQueryHandler(IDiscussionQueries queries)
    : IRequestHandler<GetDiscussionMessagesQuery, CursorPage<MessageDto>>
{
    public async Task<CursorPage<MessageDto>> Handle(GetDiscussionMessagesQuery q, CancellationToken ct)
    {
        _ = await queries.GetByIdAsync(q.DiscussionId, ct) ?? throw NotFoundException.For("Discussion", q.DiscussionId);
        return await queries.GetMessagesAsync(q.DiscussionId, q.After, q.PageSize, ct);
    }
}
