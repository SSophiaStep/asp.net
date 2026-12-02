using StayHub.Reviews.Application.Common.Models;

namespace StayHub.Reviews.Application.Common.Interfaces;

/// <summary>Критерії вибірки відгуків (фільтри + сортування + сторінка).</summary>
public sealed record ReviewFilter(
    long? HotelId,
    string? Status,
    int? MinRating,
    string? Search,
    bool? WithPhotos,
    string SortBy,
    int Page,
    int PageSize);

/// <summary>
/// Запити читання відгуків (як IOrderQueries в eShop). Реалізація в Infrastructure використовує
/// проєкції та aggregation pipeline — з MongoDB вибираються лише потрібні поля.
/// </summary>
public interface IReviewQueries
{
    Task<ReviewDto?> GetByIdAsync(string id, CancellationToken ct);
    Task<PagedResult<ReviewListItemDto>> GetListAsync(ReviewFilter filter, CancellationToken ct);
    Task<CursorPage<ReviewListItemDto>> GetFeedAsync(long? hotelId, string? after, int pageSize, CancellationToken ct);
    Task<HotelRatingDto?> GetHotelRatingAsync(long hotelId, CancellationToken ct);
}

public interface IDiscussionQueries
{
    Task<DiscussionDto?> GetByIdAsync(string id, CancellationToken ct);
    Task<PagedResult<DiscussionDto>> GetListAsync(long? hotelId, string? tag, int page, int pageSize, CancellationToken ct);
    Task<CursorPage<MessageDto>> GetMessagesAsync(string discussionId, string? after, int pageSize, CancellationToken ct);
}
