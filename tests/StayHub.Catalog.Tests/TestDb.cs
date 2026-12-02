using AutoMapper;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using StayHub.Catalog.Bll.Mapping;
using StayHub.Catalog.Dal;
using StayHub.Catalog.Dal.Seeding;

namespace StayHub.Catalog.Tests;

/// <summary>Ізольована InMemory-база з тими самими конфігураціями, HasData і програмним сідінгом.</summary>
internal static class TestDb
{
    public static async Task<CatalogDbContext> CreateSeededAsync()
    {
        var options = new DbContextOptionsBuilder<CatalogDbContext>()
            .UseInMemoryDatabase($"catalog-{Guid.NewGuid():N}")
            .Options;
        var db = new CatalogDbContext(options);
        await db.Database.EnsureCreatedAsync();                       // застосовує HasData (Amenities)
        await DbInitializer.SeedAsync(db, NullLogger.Instance);
        db.ChangeTracker.Clear();
        return db;
    }

    public static readonly MapperConfiguration MapperConfiguration =
        new(cfg => cfg.AddProfile<CatalogProfile>(), NullLoggerFactory.Instance);

    public static IMapper Mapper => MapperConfiguration.CreateMapper();
}
