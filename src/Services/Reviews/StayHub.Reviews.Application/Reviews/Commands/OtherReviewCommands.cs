using AutoMapper;
using FluentValidation;
using MediatR;
using MongoDB.Bson;
using StayHub.Reviews.Application.Common.Interfaces;
using StayHub.Reviews.Application.Common.Mappings;
using StayHub.Reviews.Application.Common.Models;
using StayHub.Reviews.Application.Common.Validation;
using StayHub.Reviews.Domain.Entities;
using StayHub.Reviews.Domain.Exceptions;
using StayHub.Reviews.Domain.Interfaces;

namespace StayHub.Reviews.Application.Reviews.Commands;

// ------------------------------------------------------------------ Delete

public sealed record DeleteReviewCommand(string Id, int? ExpectedVersion) : ICommand;

public sealed class DeleteReviewCommandValidator : AbstractValidator<DeleteReviewCommand>
{
    public DeleteReviewCommandValidator() => RuleFor(x => x.Id).MustBeObjectId();
}

public sealed class DeleteReviewCommandHandler(IReviewRepository reviews) : IRequestHandler<DeleteReviewCommand>
{
    public async Task Handle(DeleteReviewCommand cmd, CancellationToken ct)
    {
        var review = await ReviewLoader.LoadAsync(reviews, cmd.Id, cmd.ExpectedVersion, ct);
        await reviews.DeleteAsync(review.Id, review.Version, ct);
    }
}

// ------------------------------------------------------------------ Comments (вкладений масив)

public sealed record AddCommentCommand(string ReviewId, string Author, string Kind, string Text) : ICommand<CommentDto>;

public sealed class AddCommentCommandValidator : AbstractValidator<AddCommentCommand>
{
    public AddCommentCommandValidator()
    {
        RuleFor(x => x.ReviewId).MustBeObjectId();
        RuleFor(x => x.Author).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Kind!).NotEmpty().MustBeEnum<AddCommentCommand, CommentKind>();
        RuleFor(x => x.Text).NotEmpty().MaximumLength(2000);
    }
}

public sealed class AddCommentCommandHandler(IReviewRepository reviews, IMapper mapper)
    : IRequestHandler<AddCommentCommand, CommentDto>
{
    public async Task<CommentDto> Handle(AddCommentCommand cmd, CancellationToken ct)
    {
        var review = await ReviewLoader.LoadAsync(reviews, cmd.ReviewId, null, ct);
        EnumText.TryParse<CommentKind>(cmd.Kind, out var kind);

        var comment = review.AddComment(cmd.Author, kind, cmd.Text);
        await reviews.UpdateAsync(review, ct);
        return mapper.Map<CommentDto>(comment);
    }
}

public sealed record RemoveCommentCommand(string ReviewId, string CommentId) : ICommand;

public sealed class RemoveCommentCommandValidator : AbstractValidator<RemoveCommentCommand>
{
    public RemoveCommentCommandValidator()
    {
        RuleFor(x => x.ReviewId).MustBeObjectId();
        RuleFor(x => x.CommentId).MustBeObjectId();
    }
}

public sealed class RemoveCommentCommandHandler(IReviewRepository reviews) : IRequestHandler<RemoveCommentCommand>
{
    public async Task Handle(RemoveCommentCommand cmd, CancellationToken ct)
    {
        var review = await ReviewLoader.LoadAsync(reviews, cmd.ReviewId, null, ct);
        review.RemoveComment(ObjectId.Parse(cmd.CommentId));
        await reviews.UpdateAsync(review, ct);
    }
}

// ------------------------------------------------------------------ Moderation & votes

public sealed record ModerateReviewCommand(string Id, string Action, int? ExpectedVersion) : ICommand<ReviewDto>;

public sealed class ModerateReviewCommandValidator : AbstractValidator<ModerateReviewCommand>
{
    public ModerateReviewCommandValidator()
    {
        RuleFor(x => x.Id).MustBeObjectId();
        RuleFor(x => x.Action).Must(a => a is "publish" or "hide").WithMessage("Action must be publish or hide");
    }
}

public sealed class ModerateReviewCommandHandler(IReviewRepository reviews, IMapper mapper)
    : IRequestHandler<ModerateReviewCommand, ReviewDto>
{
    public async Task<ReviewDto> Handle(ModerateReviewCommand cmd, CancellationToken ct)
    {
        var review = await ReviewLoader.LoadAsync(reviews, cmd.Id, cmd.ExpectedVersion, ct);
        if (cmd.Action == "publish") review.Publish(); else review.Hide();
        await reviews.UpdateAsync(review, ct);
        return mapper.Map<ReviewDto>(review);
    }
}

public sealed record MarkReviewHelpfulCommand(string Id) : ICommand<int>;

public sealed class MarkReviewHelpfulCommandValidator : AbstractValidator<MarkReviewHelpfulCommand>
{
    public MarkReviewHelpfulCommandValidator() => RuleFor(x => x.Id).MustBeObjectId();
}

/// <summary>Голос «корисно». При конфлікті версій (паралельні голоси) повторює спробу до 3 разів.</summary>
public sealed class MarkReviewHelpfulCommandHandler(IReviewRepository reviews) : IRequestHandler<MarkReviewHelpfulCommand, int>
{
    public async Task<int> Handle(MarkReviewHelpfulCommand cmd, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            var review = await ReviewLoader.LoadAsync(reviews, cmd.Id, null, ct);
            review.MarkHelpful();
            try
            {
                await reviews.UpdateAsync(review, ct);
                return review.HelpfulVotes;
            }
            catch (ConflictException) when (attempt < 3)
            {
                // документ змінили паралельно — перечитуємо й повторюємо
            }
        }
    }
}

// ------------------------------------------------------------------ Денормалізація (подія HotelRenamed)

public sealed record RenameHotelInReviewsCommand(long HotelId, string HotelName) : ICommand<long>;

public sealed class RenameHotelInReviewsCommandValidator : AbstractValidator<RenameHotelInReviewsCommand>
{
    public RenameHotelInReviewsCommandValidator()
    {
        RuleFor(x => x.HotelId).GreaterThan(0);
        RuleFor(x => x.HotelName).NotEmpty().MaximumLength(200);
    }
}

public sealed class RenameHotelInReviewsCommandHandler(IReviewRepository reviews)
    : IRequestHandler<RenameHotelInReviewsCommand, long>
{
    public Task<long> Handle(RenameHotelInReviewsCommand cmd, CancellationToken ct)
        => reviews.RenameHotelAsync(cmd.HotelId, cmd.HotelName.Trim(), ct);
}
