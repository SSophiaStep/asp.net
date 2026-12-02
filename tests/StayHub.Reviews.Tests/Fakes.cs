using System.Collections.Concurrent;
using AutoMapper;
using MongoDB.Bson;
using StayHub.Reviews.Application.Common.Interfaces;
using StayHub.Reviews.Application.Common.Models;
using StayHub.Reviews.Domain.Entities;
using StayHub.Reviews.Domain.Exceptions;
using StayHub.Reviews.Domain.Interfaces;

namespace StayHub.Reviews.Tests;

/// <summary>In-memory репозиторій (без MongoDB) з тією ж семантикою версій.</summary>
public sealed class InMemoryReviewRepository : IReviewRepository
{
    public ConcurrentDictionary<ObjectId, Review> Store { get; } = new();
    public int AddCalls { get; private set; }

    public Task<Review?> GetByIdAsync(ObjectId id, CancellationToken ct = default)
        => Task.FromResult(Store.TryGetValue(id, out var r) ? r : null);

    public Task<bool> ExistsAsync(long hotelId, long guestId, CancellationToken ct = default)
        => Task.FromResult(Store.Values.Any(r => r.HotelId == hotelId && r.Author.GuestId == guestId));

    public Task<bool> ExistsForBookingAsync(long bookingId, CancellationToken ct = default)
        => Task.FromResult(Store.Values.Any(r => r.BookingId == bookingId));

    public Task AddAsync(Review review, CancellationToken ct = default)
    {
        AddCalls++;
        Store[review.Id] = review;
        return Task.CompletedTask;
    }

    public Task UpdateAsync(Review review, CancellationToken ct = default)
    {
        review.BumpVersion();
        Store[review.Id] = review;
        return Task.CompletedTask;
    }

    public Task DeleteAsync(ObjectId id, int expectedVersion, CancellationToken ct = default)
    {
        if (!Store.TryGetValue(id, out var r)) throw NotFoundException.For("Review", id);
        if (r.Version != expectedVersion) throw new ConflictException("version mismatch");
        Store.TryRemove(id, out _);
        return Task.CompletedTask;
    }

    public Task<long> RenameHotelAsync(long hotelId, string hotelName, CancellationToken ct = default)
    {
        var changed = Store.Values.Where(r => r.HotelId == hotelId && r.HotelName != hotelName).ToList();
        changed.ForEach(r => r.RenameHotel(hotelName));
        return Task.FromResult((long)changed.Count);
    }
}

public sealed class InMemoryReviewQueries(InMemoryReviewRepository repo, IMapper mapper) : IReviewQueries
{
    public Task<ReviewDto?> GetByIdAsync(string id, CancellationToken ct)
        => Task.FromResult(repo.Store.TryGetValue(ObjectId.Parse(id), out var r) ? mapper.Map<ReviewDto>(r) : null);

    public Task<PagedResult<ReviewListItemDto>> GetListAsync(ReviewFilter f, CancellationToken ct)
    {
        var items = repo.Store.Values.Where(r => f.HotelId is null || r.HotelId == f.HotelId)
            .OrderByDescending(r => r.Id)
            .Select(r => new ReviewListItemDto(r.Id.ToString(), r.HotelId, r.HotelName, r.Author.DisplayName, r.Rating.Value,
                r.Title, r.Text, r.Comments.Count, r.HelpfulVotes, r.Photos.Count > 0, "published", r.CreatedAt, r.Version))
            .ToList();
        return Task.FromResult(new PagedResult<ReviewListItemDto>(
            items.Skip((f.Page - 1) * f.PageSize).Take(f.PageSize).ToList(), items.Count, f.Page, f.PageSize));
    }

    public Task<CursorPage<ReviewListItemDto>> GetFeedAsync(long? hotelId, string? after, int pageSize, CancellationToken ct)
        => Task.FromResult(new CursorPage<ReviewListItemDto>([], null, pageSize));

    public Task<HotelRatingDto?> GetHotelRatingAsync(long hotelId, CancellationToken ct)
        => Task.FromResult<HotelRatingDto?>(null);
}
