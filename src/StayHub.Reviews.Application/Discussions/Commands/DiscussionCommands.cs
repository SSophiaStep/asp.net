using AutoMapper;
using FluentValidation;
using MediatR;
using MongoDB.Bson;
using StayHub.Reviews.Application.Common.Interfaces;
using StayHub.Reviews.Application.Common.Models;
using StayHub.Reviews.Application.Common.Validation;
using StayHub.Reviews.Domain.Entities;
using StayHub.Reviews.Domain.Exceptions;
using StayHub.Reviews.Domain.Interfaces;
using StayHub.Reviews.Domain.ValueObjects;

namespace StayHub.Reviews.Application.Discussions.Commands;

// ------------------------------------------------------------------ Create

public sealed record CreateDiscussionCommand(
    long HotelId,
    string HotelName,
    string Topic,
    long GuestId,
    string AuthorName,
    IReadOnlyList<string>? Tags = null,
    string? ReviewId = null) : ICommand<string>;

public sealed class CreateDiscussionCommandValidator : AbstractValidator<CreateDiscussionCommand>
{
    public CreateDiscussionCommandValidator(IReviewRepository reviews)
    {
        RuleFor(x => x.HotelId).GreaterThan(0);
        RuleFor(x => x.HotelName).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Topic).NotEmpty().Length(3, 200);
        RuleFor(x => x.GuestId).GreaterThanOrEqualTo(0);
        RuleFor(x => x.AuthorName).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Tags).Must(t => t is null || (t.Count <= 10 && t.All(s => s.Trim().Length is >= 1 and <= 30)))
            .WithMessage("Tags: up to 10 tags, 1..30 characters each");
        RuleFor(x => x.ReviewId).MustBeObjectIdIfPresent()
            // асинхронна перевірка посилання на інший документ
            .MustAsync(async (id, ct) => id is null || await reviews.GetByIdAsync(ObjectId.Parse(id), ct) is not null)
            .WithMessage("Referenced review does not exist")
            .When(x => x.ReviewId is null || Rules.IsObjectId(x.ReviewId));
    }
}

public sealed class CreateDiscussionCommandHandler(IDiscussionRepository discussions, IReviewRepository reviews)
    : IRequestHandler<CreateDiscussionCommand, string>
{
    public async Task<string> Handle(CreateDiscussionCommand cmd, CancellationToken ct)
    {
        ObjectId? reviewId = cmd.ReviewId is null ? null : ObjectId.Parse(cmd.ReviewId);
        var discussion = new Discussion(cmd.HotelId, cmd.HotelName, cmd.Topic,
            new Author(cmd.GuestId, cmd.AuthorName), cmd.Tags, reviewId);

        await discussions.AddAsync(discussion, ct);

        // reference review → discussion (eventual consistency: другий документ оновлюється окремо)
        if (reviewId is not null && await reviews.GetByIdAsync(reviewId.Value, ct) is { } review)
        {
            review.LinkDiscussion(discussion.Id);
            await reviews.UpdateAsync(review, ct);
        }

        return discussion.Id.ToString();
    }
}

// ------------------------------------------------------------------ Post message (2 колекції)

public sealed record PostMessageCommand(
    string DiscussionId,
    long GuestId,
    string AuthorName,
    string Text,
    bool IsStaff = false,
    string? ReplyTo = null) : ICommand<MessageDto>;

public sealed class PostMessageCommandValidator : AbstractValidator<PostMessageCommand>
{
    public PostMessageCommandValidator()
    {
        RuleFor(x => x.DiscussionId).MustBeObjectId();
        RuleFor(x => x.GuestId).GreaterThanOrEqualTo(0);
        RuleFor(x => x.AuthorName).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Text).NotEmpty().MaximumLength(4000);
        RuleFor(x => x.ReplyTo).MustBeObjectIdIfPresent();
    }
}

/// <summary>
/// Повідомлення пишеться в колекцію messages, а прев'ю й лічильник — у документ discussions (гібридна модель).
/// Два документи без транзакції (транзакції MongoDB потребують replica set): спочатку вставка повідомлення,
/// потім оновлення обговорення з optimistic concurrency і повтором при конфлікті.
/// </summary>
public sealed class PostMessageCommandHandler(IDiscussionRepository discussions, IMessageRepository messages, IMapper mapper)
    : IRequestHandler<PostMessageCommand, MessageDto>
{
    public async Task<MessageDto> Handle(PostMessageCommand cmd, CancellationToken ct)
    {
        var discussionId = ObjectId.Parse(cmd.DiscussionId);
        var discussion = await discussions.GetByIdAsync(discussionId, ct)
                         ?? throw NotFoundException.For("Discussion", cmd.DiscussionId);
        if (discussion.Status == DiscussionStatus.Closed) throw new DomainException("Discussion is closed");

        var message = new Message(discussionId, new Author(cmd.GuestId, cmd.AuthorName), cmd.Text, cmd.IsStaff,
            cmd.ReplyTo is null ? null : ObjectId.Parse(cmd.ReplyTo));
        await messages.AddAsync(message, ct);

        for (var attempt = 1; ; attempt++)
        {
            discussion.RegisterMessage(message);
            try
            {
                await discussions.UpdateAsync(discussion, ct);
                break;
            }
            catch (ConflictException) when (attempt < 3)
            {
                discussion = await discussions.GetByIdAsync(discussionId, ct)
                             ?? throw NotFoundException.For("Discussion", cmd.DiscussionId);
            }
        }

        return mapper.Map<MessageDto>(message);
    }
}

// ------------------------------------------------------------------ Close / reopen

public sealed record SetDiscussionStatusCommand(string Id, bool Open, int? ExpectedVersion) : ICommand;

public sealed class SetDiscussionStatusCommandValidator : AbstractValidator<SetDiscussionStatusCommand>
{
    public SetDiscussionStatusCommandValidator() => RuleFor(x => x.Id).MustBeObjectId();
}

public sealed class SetDiscussionStatusCommandHandler(IDiscussionRepository discussions)
    : IRequestHandler<SetDiscussionStatusCommand>
{
    public async Task Handle(SetDiscussionStatusCommand cmd, CancellationToken ct)
    {
        var discussion = await discussions.GetByIdAsync(ObjectId.Parse(cmd.Id), ct)
                         ?? throw NotFoundException.For("Discussion", cmd.Id);
        if (cmd.ExpectedVersion is not null && cmd.ExpectedVersion != discussion.Version)
            throw new ConflictException($"Discussion {cmd.Id} has version {discussion.Version}, expected {cmd.ExpectedVersion}");

        if (cmd.Open) discussion.Reopen(); else discussion.Close();
        await discussions.UpdateAsync(discussion, ct);
    }
}
