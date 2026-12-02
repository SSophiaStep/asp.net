using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using StayHub.Reviews.Application.Common.Interfaces;
using StayHub.Reviews.Application.Common.Validation;
using StayHub.Reviews.Domain.Entities;
using StayHub.Reviews.Domain.Interfaces;
using StayHub.Reviews.Domain.ValueObjects;

namespace StayHub.Reviews.Application.Reviews.Commands;

/// <summary>Створити відгук. Повертає Id (рядок ObjectId).</summary>
public sealed record CreateReviewCommand(
    long HotelId,
    string HotelName,
    long GuestId,
    string AuthorName,
    int Rating,
    string Text,
    string? Title = null,
    string? RoomTypeName = null,
    string? Country = null,
    string? TripType = null,
    string? Language = null,
    long? BookingId = null,
    DateTime? CheckIn = null,
    DateTime? CheckOut = null,
    IReadOnlyDictionary<string, int>? SubRatings = null,
    IReadOnlyList<string>? Photos = null) : ICommand<string>;

public sealed class CreateReviewCommandValidator : AbstractValidator<CreateReviewCommand>
{
    public CreateReviewCommandValidator(IReviewRepository reviews)
    {
        RuleFor(x => x.HotelId).GreaterThan(0);
        RuleFor(x => x.HotelName).NotEmpty().MaximumLength(200);
        RuleFor(x => x.GuestId).GreaterThan(0);
        RuleFor(x => x.AuthorName).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Rating).InclusiveBetween(1, 5);
        RuleFor(x => x.Text).NotEmpty().MaximumLength(5000);
        RuleFor(x => x.Title).MaximumLength(200);
        RuleFor(x => x.Country).Length(2).Matches("^[A-Za-z]{2}$").When(x => x.Country is not null);
        RuleFor(x => x.TripType).MustBeEnum<CreateReviewCommand, TripType>();
        RuleFor(x => x.Language).Matches("^[a-z]{2}$").When(x => x.Language is not null)
            .WithMessage("Language must be a 2-letter ISO 639-1 code, e.g. uk");
        RuleFor(x => x.SubRatings).ValidSubRatings();
        RuleFor(x => x.Photos).Must(p => p is null || (p.Count <= 20 && p.All(u => !string.IsNullOrWhiteSpace(u))))
            .WithMessage("Photos: up to 20 non-empty URLs");

        // підтверджений відгук: bookingId + період проживання разом
        RuleFor(x => x.BookingId).GreaterThan(0).When(x => x.BookingId is not null);
        RuleFor(x => x).Must(x => (x.BookingId is null) == (x.CheckIn is null && x.CheckOut is null))
            .WithName("BookingId").WithMessage("BookingId, CheckIn and CheckOut must be specified together");
        RuleFor(x => x.CheckOut).GreaterThan(x => x.CheckIn).When(x => x.CheckIn is not null && x.CheckOut is not null)
            .WithMessage("CheckOut must be later than CheckIn");

        // АСИНХРОННА валідація із запитом до MongoDB: один відгук від гостя на готель
        RuleFor(x => x)
            .MustAsync(async (cmd, ct) => !await reviews.ExistsAsync(cmd.HotelId, cmd.GuestId, ct))
            .WithName("GuestId").WithMessage("You have already reviewed this hotel")
            .When(x => x.HotelId > 0 && x.GuestId > 0);
        RuleFor(x => x.BookingId)
            .MustAsync(async (bookingId, ct) => !await reviews.ExistsForBookingAsync(bookingId!.Value, ct))
            .WithMessage("A review for this booking already exists")
            .When(x => x.BookingId is > 0);
    }
}

public sealed class CreateReviewCommandHandler(IReviewRepository reviews, ILogger<CreateReviewCommandHandler> logger)
    : IRequestHandler<CreateReviewCommand, string>
{
    public async Task<string> Handle(CreateReviewCommand cmd, CancellationToken ct)
    {
        var stay = cmd.BookingId is not null ? new StayPeriod(cmd.CheckIn!.Value, cmd.CheckOut!.Value) : null;

        var review = new Review(
            cmd.HotelId, cmd.HotelName,
            new Author(cmd.GuestId, cmd.AuthorName, cmd.Country),
            new Rating(cmd.Rating),
            cmd.Text, cmd.Title, cmd.RoomTypeName, Rules.ParseTripType(cmd.TripType), cmd.Language,
            cmd.BookingId, stay);

        if (cmd.SubRatings is { Count: > 0 }) review.SetSubRatings(cmd.SubRatings);
        foreach (var photo in cmd.Photos ?? []) review.AddPhoto(photo);

        await reviews.AddAsync(review, ct);
        logger.LogInformation("Review {ReviewId} created for hotel {HotelId} by guest {GuestId}",
            review.Id, cmd.HotelId, cmd.GuestId);
        return review.Id.ToString();
    }
}
