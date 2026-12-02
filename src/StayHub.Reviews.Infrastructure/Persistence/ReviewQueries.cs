using AutoMapper;
using MongoDB.Bson;
using MongoDB.Driver;
using StayHub.Reviews.Application.Common.Interfaces;
using StayHub.Reviews.Application.Common.Models;
using StayHub.Reviews.Domain.Entities;

namespace StayHub.Reviews.Infrastructure.Persistence;

/// <summary>
/// Сторона читання (CQRS): aggregation pipeline з $match / $sort / $skip / $limit / $project / $facet / $group.
/// Пагінація, фільтрація й сортування виконуються в MongoDB; списки проєктуються одразу в DTO —
/// з БД вибираються лише потрібні поля (commentsCount рахує $size, а не .NET).
/// </summary>
public sealed class ReviewQueries(MongoDbContext context, IMapper mapper) : IReviewQueries
{
    private IMongoCollection<BsonDocument> Raw => context.Raw(MongoDbContext.ReviewsCollection);

    private static readonly BsonDocument ListProjection = new()
    {
        { "hotelId", 1 },
        { "hotelName", 1 },
        { "authorName", "$author.displayName" },
        { "rating", 1 },
        { "title", 1 },
        { "text", 1 },
        { "commentsCount", new BsonDocument("$size", new BsonDocument("$ifNull", new BsonArray { "$comments", new BsonArray() })) },
        { "helpfulVotes", new BsonDocument("$ifNull", new BsonArray { "$helpfulVotes", 0 }) },
        { "hasPhotos", new BsonDocument("$gt", new BsonArray
            { new BsonDocument("$size", new BsonDocument("$ifNull", new BsonArray { "$photos", new BsonArray() })), 0 }) },
        { "status", 1 },
        { "createdAt", 1 },
        { "version", new BsonDocument("$ifNull", new BsonArray { "$version", 0 }) }
    };

    public async Task<ReviewDto?> GetByIdAsync(string id, CancellationToken ct)
    {
        var review = await context.Reviews.Find(r => r.Id == ObjectId.Parse(id)).FirstOrDefaultAsync(ct);
        return review is null ? null : mapper.Map<ReviewDto>(review);
    }

    public async Task<PagedResult<ReviewListItemDto>> GetListAsync(ReviewFilter f, CancellationToken ct)
    {
        var match = new BsonDocument();
        if (!string.IsNullOrWhiteSpace(f.Search))
            match.Add("$text", new BsonDocument("$search", f.Search.Trim()));        // text-індекс tx_reviews_text
        if (f.HotelId is not null) match.Add("hotelId", f.HotelId.Value);
        if (!string.IsNullOrWhiteSpace(f.Status)) match.Add("status", f.Status.ToLowerInvariant());
        if (f.MinRating is not null) match.Add("rating", new BsonDocument("$gte", f.MinRating.Value));
        if (f.WithPhotos is not null) match.Add("photos.0", new BsonDocument("$exists", f.WithPhotos.Value));

        var sort = f.SortBy switch
        {
            "oldest" => new BsonDocument { { "createdAt", 1 }, { "_id", 1 } },
            "rating" => new BsonDocument { { "rating", -1 }, { "createdAt", -1 }, { "_id", -1 } },
            "helpful" => new BsonDocument { { "helpfulVotes", -1 }, { "createdAt", -1 }, { "_id", -1 } },
            _ => new BsonDocument { { "createdAt", -1 }, { "_id", -1 } }       // newest — індекс {hotelId, status, createdAt}
        };

        PipelineDefinition<BsonDocument, BsonDocument> pipeline = new[]
        {
            new BsonDocument("$match", match),
            new BsonDocument("$facet", new BsonDocument
            {
                { "items", new BsonArray
                    {
                        new BsonDocument("$sort", sort),
                        new BsonDocument("$skip", (f.Page - 1) * f.PageSize),
                        new BsonDocument("$limit", f.PageSize),
                        new BsonDocument("$project", ListProjection)
                    }
                },
                { "total", new BsonArray { new BsonDocument("$count", "n") } }
            })
        };

        var result = await Raw.Aggregate(pipeline, cancellationToken: ct).FirstOrDefaultAsync(ct);
        var items = result?["items"].AsBsonArray.Select(v => ToListItem(v.AsBsonDocument)).ToList() ?? [];
        var total = result?["total"].AsBsonArray.FirstOrDefault()?["n"].ToInt64() ?? 0;

        return new PagedResult<ReviewListItemDto>(items, total, f.Page, f.PageSize);
    }

    /// <summary>
    /// Курсорна пагінація: наступні pageSize відгуків ПІСЛЯ курсора (_id &lt; after).
    /// ObjectId зростає разом із часом створення, тому сортування за _id = «нові спочатку».
    /// </summary>
    public async Task<CursorPage<ReviewListItemDto>> GetFeedAsync(long? hotelId, string? after, int pageSize, CancellationToken ct)
    {
        var match = new BsonDocument("status", "published");
        if (hotelId is not null) match.Add("hotelId", hotelId.Value);
        if (after is not null) match.Add("_id", new BsonDocument("$lt", ObjectId.Parse(after)));

        PipelineDefinition<BsonDocument, BsonDocument> pipeline = new[]
        {
            new BsonDocument("$match", match),
            new BsonDocument("$sort", new BsonDocument("_id", -1)),
            new BsonDocument("$limit", pageSize + 1),                      // +1 — щоб знати, чи є наступна сторінка
            new BsonDocument("$project", ListProjection)
        };

        var docs = await Raw.Aggregate(pipeline, cancellationToken: ct).ToListAsync(ct);
        var hasMore = docs.Count > pageSize;
        var items = docs.Take(pageSize).Select(ToListItem).ToList();
        return new CursorPage<ReviewListItemDto>(items, hasMore ? items[^1].Id : null, pageSize);
    }

    /// <summary>Рейтинг готелю: $match → $group (середнє, кількість, розподіл) + середні підоцінки ($objectToArray/$unwind).</summary>
    public async Task<HotelRatingDto?> GetHotelRatingAsync(long hotelId, CancellationToken ct)
    {
        var match = new BsonDocument("$match", new BsonDocument { { "hotelId", hotelId }, { "status", "published" } });

        var group = new BsonDocument
        {
            { "_id", "$hotelId" },
            { "hotelName", new BsonDocument("$last", "$hotelName") },
            { "average", new BsonDocument("$avg", "$rating") },
            { "count", new BsonDocument("$sum", 1) }
        };
        for (var r = 1; r <= 5; r++)
            group.Add($"r{r}", new BsonDocument("$sum",
                new BsonDocument("$cond", new BsonArray { new BsonDocument("$eq", new BsonArray { "$rating", r }), 1, 0 })));

        PipelineDefinition<BsonDocument, BsonDocument> summaryPipeline = new[] { match, new BsonDocument("$group", group) };
        var summary = await Raw.Aggregate(summaryPipeline, cancellationToken: ct).FirstOrDefaultAsync(ct);
        if (summary is null) return null;

        PipelineDefinition<BsonDocument, BsonDocument> subPipeline = new[]
        {
            match,
            new BsonDocument("$project", new BsonDocument("sr", new BsonDocument("$objectToArray", "$subRatings"))),
            new BsonDocument("$unwind", "$sr"),
            new BsonDocument("$group", new BsonDocument { { "_id", "$sr.k" }, { "avg", new BsonDocument("$avg", "$sr.v") } }),
            new BsonDocument("$sort", new BsonDocument("_id", 1))
        };
        var subRatings = await Raw.Aggregate(subPipeline, cancellationToken: ct).ToListAsync(ct);

        return new HotelRatingDto(
            hotelId,
            summary["hotelName"].AsString,
            Math.Round(summary["average"].ToDouble(), 2),
            summary["count"].ToInt32(),
            Enumerable.Range(1, 5).ToDictionary(r => r.ToString(), r => summary[$"r{r}"].ToInt32()),
            subRatings.ToDictionary(d => d["_id"].AsString, d => Math.Round(d["avg"].ToDouble(), 2)));
    }

    internal static ReviewListItemDto ToListItem(BsonDocument d) => new(
        d["_id"].AsObjectId.ToString(),
        d["hotelId"].ToInt64(),
        d.GetValue("hotelName", "").AsString,
        d.GetValue("authorName", "").AsString,
        d["rating"].ToInt32(),
        d.TryGetValue("title", out var title) && !title.IsBsonNull ? title.AsString : null,
        d.GetValue("text", "").AsString,
        d["commentsCount"].ToInt32(),
        d["helpfulVotes"].ToInt32(),
        d["hasPhotos"].ToBoolean(),
        d.GetValue("status", "published").AsString,
        d["createdAt"].ToUniversalTime(),
        d["version"].ToInt32());
}

public sealed class DiscussionQueries(MongoDbContext context, IMapper mapper) : IDiscussionQueries
{
    public async Task<DiscussionDto?> GetByIdAsync(string id, CancellationToken ct)
    {
        var discussion = await context.Discussions.Find(d => d.Id == ObjectId.Parse(id)).FirstOrDefaultAsync(ct);
        return discussion is null ? null : mapper.Map<DiscussionDto>(discussion);
    }

    public async Task<PagedResult<DiscussionDto>> GetListAsync(long? hotelId, string? tag, int page, int pageSize,
        CancellationToken ct)
    {
        var filter = Builders<Discussion>.Filter.Empty;
        if (hotelId is not null) filter &= Builders<Discussion>.Filter.Eq(d => d.HotelId, hotelId.Value);
        if (!string.IsNullOrWhiteSpace(tag)) filter &= Builders<Discussion>.Filter.AnyEq("tags", tag);

        var total = await context.Discussions.CountDocumentsAsync(filter, cancellationToken: ct);
        var items = await context.Discussions.Find(filter)
            .SortByDescending(d => d.LastActivityAt)                // індекс { hotelId, lastActivityAt }
            .Skip((page - 1) * pageSize)
            .Limit(pageSize)
            .ToListAsync(ct);

        return new PagedResult<DiscussionDto>(mapper.Map<List<DiscussionDto>>(items), total, page, pageSize);
    }

    /// <summary>Повідомлення в хронологічному порядку з курсором (_id &gt; after).</summary>
    public async Task<CursorPage<MessageDto>> GetMessagesAsync(string discussionId, string? after, int pageSize,
        CancellationToken ct)
    {
        var filter = Builders<Message>.Filter.Eq(m => m.DiscussionId, ObjectId.Parse(discussionId));
        if (after is not null) filter &= Builders<Message>.Filter.Gt(m => m.Id, ObjectId.Parse(after));

        var docs = await context.Messages.Find(filter).SortBy(m => m.Id).Limit(pageSize + 1).ToListAsync(ct);
        var hasMore = docs.Count > pageSize;
        var items = mapper.Map<List<MessageDto>>(docs.Take(pageSize).ToList());
        return new CursorPage<MessageDto>(items, hasMore ? items[^1].Id : null, pageSize);
    }
}
