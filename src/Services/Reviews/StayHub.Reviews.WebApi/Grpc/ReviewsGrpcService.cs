using StayHub.Security;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using MediatR;
using StayHub.Reviews.Application.Reviews.Queries;
using StayHub.Reviews.Domain.Exceptions;
using StayHub.Reviews.Grpc;

namespace StayHub.Reviews.WebApi.Grpc;

/// <summary>
/// gRPC-адаптер над Application-шаром Лаб. 04: ті самі MediatR-запити (і ті самі pipeline behaviors —
/// логування, валідація, трасування), що й у REST-контролерів.
/// NotFoundException → NOT_FOUND, ValidationException → INVALID_ARGUMENT.
/// </summary>
[RequirePermission(Permissions.ReviewsRead)]                        // Лаб. 09: Aggregator — токен Client Credentials (reviews.read)
public sealed class ReviewsGrpcService(ISender mediator) : ReviewsService.ReviewsServiceBase
{
    public const int MaxCount = 20;

    public override async Task<HotelRatingReply> GetHotelRating(HotelRequest request, ServerCallContext context)
    {
        if (request.HotelId <= 0)
            throw new RpcException(new Status(StatusCode.InvalidArgument, "HotelId must be positive"));

        var rating = await Call(() => mediator.Send(new GetHotelRatingQuery(request.HotelId), context.CancellationToken));
        var reply = new HotelRatingReply
        {
            HotelId = rating.HotelId, AverageRating = rating.AverageRating, ReviewsCount = rating.ReviewsCount
        };
        foreach (var (name, value) in rating.SubRatingsAverage) reply.SubRatings[name] = value;
        return reply;
    }

    public override async Task<ReviewsReply> GetLatestReviews(LatestReviewsRequest request, ServerCallContext context)
    {
        if (request.HotelId <= 0)
            throw new RpcException(new Status(StatusCode.InvalidArgument, "HotelId must be positive"));
        if (request.Count is < 1 or > MaxCount)
            throw new RpcException(new Status(StatusCode.InvalidArgument, $"Count must be 1..{MaxCount}"));

        var page = await Call(() => mediator.Send(
            new GetReviewsListQuery(HotelId: request.HotelId, SortBy: "newest", Page: 1, PageSize: request.Count),
            context.CancellationToken));

        var reply = new ReviewsReply { TotalCount = page.TotalCount };
        reply.Items.AddRange(page.Items.Select(r =>
        {
            var item = new ReviewItem
            {
                Id = r.Id, HotelId = r.HotelId, AuthorName = r.AuthorName, Rating = r.Rating, Text = r.Text,
                HelpfulVotes = r.HelpfulVotes, CreatedAt = Timestamp.FromDateTime(DateTime.SpecifyKind(r.CreatedAt, DateTimeKind.Utc))
            };
            if (r.Title is not null) item.Title = r.Title;                          // optional: null ≠ ""
            return item;
        }));
        return reply;
    }

    private static async Task<T> Call<T>(Func<Task<T>> action)
    {
        try
        {
            return await action();
        }
        catch (NotFoundException ex)
        {
            throw new RpcException(new Status(StatusCode.NotFound, ex.Message));
        }
        catch (FluentValidation.ValidationException ex)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, string.Join("; ", ex.Errors.Select(e => e.ErrorMessage))));
        }
        catch (DomainException ex)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, ex.Message));
        }
    }
}
