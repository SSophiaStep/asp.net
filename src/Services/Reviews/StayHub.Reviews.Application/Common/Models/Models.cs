namespace StayHub.Reviews.Application.Common.Models;

/// <summary>Сторінка з offset-пагінацією (skip/limit виконуються в MongoDB).</summary>
public sealed record PagedResult<T>(IReadOnlyList<T> Items, long TotalCount, int Page, int PageSize)
{
    public int TotalPages => PageSize == 0 ? 0 : (int)Math.Ceiling(TotalCount / (double)PageSize);
    public bool HasNext => Page < TotalPages;
    public bool HasPrevious => Page > 1;
}

/// <summary>
/// Сторінка з курсорною пагінацією: наступна сторінка починається ПІСЛЯ останнього документа
/// (_id &lt; cursor), а не через skip, який сповільнюється зі зростанням номера сторінки.
/// </summary>
public sealed record CursorPage<T>(IReadOnlyList<T> Items, string? NextCursor, int PageSize)
{
    public bool HasMore => NextCursor is not null;
}
