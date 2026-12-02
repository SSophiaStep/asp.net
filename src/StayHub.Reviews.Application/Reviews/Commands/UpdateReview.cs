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

namespace StayHub.Reviews.Application.Reviews.Commands;

/// <summary>Редагувати відгук. ExpectedVersion — з заголовка If-Match (optimistic concurrency).</summary>
public sealed record UpdateReviewCommand(
    string Id,
    int? ExpectedVersion,
    int Rating,
    string Text,
    string? Title = null,
    string? TripType = null,
    string? Language = null,
    IReadOnlyDictionary<string, int>? SubRatings = null) : ICommand<ReviewDto>;

public sealed class UpdateReviewCommandValidator : AbstractValidator<UpdateReviewCommand>
{
    public UpdateReviewCommandValidator()
    {
        RuleFor(x => x.Id).MustBeObjectId();
        RuleFor(x => x.ExpectedVersion).GreaterThanOrEqualTo(0).When(x => x.ExpectedVersion is not null);
        RuleFor(x => x.Rating).InclusiveBetween(1, 5);
        RuleFor(x => x.Text).NotEmpty().MaximumLength(5000);
        RuleFor(x => x.Title).MaximumLength(200);
        RuleFor(x => x.TripType).MustBeEnum<UpdateReviewCommand, TripType>();
        RuleFor(x => x.Language).Matches("^[a-z]{2}$").When(x => x.Language is not null);
        RuleFor(x => x.SubRatings).ValidSubRatings();
    }
}

public sealed class UpdateReviewCommandHandler(IReviewRepository reviews, IMapper mapper)
    : IRequestHandler<UpdateReviewCommand, ReviewDto>
{
    public async Task<ReviewDto> Handle(UpdateReviewCommand cmd, CancellationToken ct)
    {
        var review = await ReviewLoader.LoadAsync(reviews, cmd.Id, cmd.ExpectedVersion, ct);

        review.Edit(new Rating(cmd.Rating), cmd.Title, cmd.Text, Rules.ParseTripType(cmd.TripType), cmd.Language);
        if (cmd.SubRatings is not null) review.SetSubRatings(cmd.SubRatings);

        await reviews.UpdateAsync(review, ct);                  // ReplaceOne з фільтром { _id, version }
        return mapper.Map<ReviewDto>(review);
    }
}

/// <summary>Завантаження відгуку з перевіркою очікуваної версії (If-Match).</summary>
internal static class ReviewLoader
{
    public static async Task<Review> LoadAsync(IReviewRepository reviews, string id, int? expectedVersion, CancellationToken ct)
    {
        var review = await reviews.GetByIdAsync(ObjectId.Parse(id), ct) ?? throw NotFoundException.For("Review", id);
        if (expectedVersion is not null && expectedVersion != review.Version)
            throw new ConflictException(
                $"Review {id} has version {review.Version}, but version {expectedVersion} was expected. Reload and retry.");
        return review;
    }
}
