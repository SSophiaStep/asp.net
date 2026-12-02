using System.Diagnostics.Metrics;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StayHub.Catalog.Bll.Caching;
using StayHub.Catalog.Bll.Dtos;
using StayHub.Catalog.Bll.Services;
using StayHub.Catalog.Dal;

namespace StayHub.Catalog.Tests;

/// <summary>Лаб. 06: дворівневий кеш (L1 пам'ять → L2 «Redis» → БД), інвалідація, деградація без Redis.</summary>
public class CacheTests
{
    private static readonly CacheProfile Profile = new("test", TimeSpan.FromMinutes(1), null, TimeSpan.FromMinutes(5));

    private sealed record Dto(int Id, string Name);

    private static (TwoLevelCache Cache, MemoryCache L1, IDistributedCache L2) Create(IDistributedCache? l2 = null)
    {
        var l1 = new MemoryCache(new MemoryCacheOptions { SizeLimit = 100, TrackStatistics = true });
        var distributed = l2 ?? new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));
        var meters = new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<IMeterFactory>();
        return (new TwoLevelCache(l1, distributed, new CacheMetrics(meters, l1), NullLogger<TwoLevelCache>.Instance), l1, distributed);
    }

    [Fact]
    public async Task Second_read_comes_from_L1_without_calling_database()
    {
        var (cache, _, _) = Create();
        var dbCalls = 0;
        Task<Dto?> Load(CancellationToken _) { dbCalls++; return Task.FromResult<Dto?>(new Dto(1, "Буковина")); }

        await cache.GetOrCreateAsync("catalog:hotel:1", Profile, Load, default);
        var second = await cache.GetOrCreateAsync("catalog:hotel:1", Profile, Load, default);

        Assert.Equal(1, dbCalls);
        Assert.Equal("Буковина", second!.Name);
    }

    [Fact]
    public async Task L2_hit_refills_L1_on_the_way_back()
    {
        var shared = new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));
        var (replicaA, _, _) = Create(shared);
        var (replicaB, l1B, _) = Create(shared);                          // друга «репліка» з власним L1
        await replicaA.GetOrCreateAsync("catalog:hotel:2", Profile, _ => Task.FromResult<Dto?>(new Dto(2, "Зорі")), default);

        var dbCalls = 0;
        var fromB = await replicaB.GetOrCreateAsync("catalog:hotel:2", Profile,
            _ => { dbCalls++; return Task.FromResult<Dto?>(null); }, default);

        Assert.Equal(0, dbCalls);                                         // прочитано з L2 (Redis)
        Assert.Equal("Зорі", fromB!.Name);
        Assert.True(l1B.TryGetValue("catalog:hotel:2", out _));          // L1 заповнено
    }

    [Fact]
    public async Task Invalidate_removes_key_from_both_levels()
    {
        var (cache, l1, l2) = Create();
        await cache.GetOrCreateAsync("catalog:hotel:3", Profile, _ => Task.FromResult<Dto?>(new Dto(3, "Old")), default);

        await cache.InvalidateAsync("HotelUpdated", default, "catalog:hotel:3");

        Assert.False(l1.TryGetValue("catalog:hotel:3", out _));
        Assert.Null(await l2.GetAsync("catalog:hotel:3"));
    }

    [Fact]
    public async Task Redis_failure_degrades_to_database_and_reports_L2_unavailable()
    {
        var (cache, _, _) = Create(new BrokenDistributedCache());

        var value = await cache.GetOrCreateAsync("catalog:hotel:4", Profile, _ => Task.FromResult<Dto?>(new Dto(4, "DB")), default);

        Assert.Equal("DB", value!.Name);                                  // запит не впав
        Assert.False(cache.GetStatus().L2Available);                      // L2 вимкнено на 30 с
        var health = await new CacheHealthCheck(cache).CheckHealthAsync(new(), default);
        Assert.Equal(Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Degraded, health.Status);
    }

    [Fact]
    public async Task L1_entries_have_size_so_size_limit_is_enforced()
    {
        var (cache, l1, _) = Create();
        var big = new CacheProfile("big", TimeSpan.FromMinutes(1), null, TimeSpan.FromMinutes(5), Size: 60);
        await cache.GetOrCreateAsync("k1", big, _ => Task.FromResult<Dto?>(new Dto(1, "a")), default);
        await cache.GetOrCreateAsync("k2", big, _ => Task.FromResult<Dto?>(new Dto(2, "b")), default);

        Assert.True(l1.GetCurrentStatistics()!.CurrentEstimatedSize <= 100);   // другий запис не влазить у SizeLimit
    }

    [Fact]
    public async Task Cached_hotel_service_serves_cache_and_invalidates_after_update()
    {
        await using var db = await TestDb.CreateSeededAsync();
        var (cache, _, _) = Create();
        var inner = new HotelService(new UnitOfWork(db), TestDb.Mapper, NullLogger<HotelService>.Instance);
        var service = new CachedHotelService(inner, cache);
        var first = await service.GetByIdAsync(1);

        // змінюємо БД в обхід сервісу: кеш має віддати стару (закешовану) версію
        var entity = await db.Hotels.FindAsync(1);
        entity!.Rename("Змінено напряму в БД");
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        Assert.Equal(first.Name, (await service.GetByIdAsync(1)).Name);

        // зміна через сервіс → інвалідація → наступний GET читає БД
        await service.UpdateAsync(1, new UpdateHotelDto
        {
            Name = "Оновлено через API", Slug = first.Slug, City = first.City, Address = first.Address, StarRating = first.StarRating
        });
        Assert.Equal("Оновлено через API", (await service.GetByIdAsync(1)).Name);
    }

    [Fact]
    public async Task Hotel_list_pages_are_invalidated_by_version_bump()
    {
        await using var db = await TestDb.CreateSeededAsync();
        var (cache, _, _) = Create();
        var service = new CachedHotelService(new HotelService(new UnitOfWork(db), TestDb.Mapper, NullLogger<HotelService>.Instance), cache);
        var query = new HotelQuery { PublishedOnly = false, PageSize = 100 };
        var before = await service.GetListAsync(query);

        await service.CreateAsync(new CreateHotelDto
        {
            Name = "Новий готель", Slug = "novyi-hotel", City = "Київ", Address = "вул. Нова, 1", StarRating = 3
        });

        var after = await service.GetListAsync(new HotelQuery { PublishedOnly = false, PageSize = 100 });
        Assert.Equal(before.TotalCount + 1, after.TotalCount);
    }

    private sealed class BrokenDistributedCache : IDistributedCache
    {
        private static Exception Down() => new InvalidOperationException("Redis connection refused (test)");
        public byte[]? Get(string key) => throw Down();
        public Task<byte[]?> GetAsync(string key, CancellationToken token = default) => throw Down();
        public void Set(string key, byte[] value, DistributedCacheEntryOptions options) => throw Down();
        public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default) => throw Down();
        public void Refresh(string key) => throw Down();
        public Task RefreshAsync(string key, CancellationToken token = default) => throw Down();
        public void Remove(string key) => throw Down();
        public Task RemoveAsync(string key, CancellationToken token = default) => throw Down();
    }
}
