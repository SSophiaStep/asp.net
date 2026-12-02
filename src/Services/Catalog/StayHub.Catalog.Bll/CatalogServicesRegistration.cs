using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StayHub.Catalog.Bll.Abstractions;
using StayHub.Catalog.Bll.Caching;
using StayHub.Catalog.Bll.Events;
using StayHub.Catalog.Bll.Metrics;
using StayHub.Catalog.Bll.Mapping;
using StayHub.Catalog.Bll.Services;
using StayHub.Catalog.Bll.Validators;
using StayHub.Catalog.Dal;
using StayHub.Catalog.Dal.Abstractions;
using StayHub.Catalog.Dal.Seeding;

namespace StayHub.Catalog.Bll;

public static class CatalogServicesRegistration
{
    /// <summary>DbContext, Unit of Work і сервіси — Scoped (один екземпляр на HTTP-запит); AutoMapper; валідатори.</summary>
    public static IServiceCollection AddCatalogServices(this IServiceCollection services, string connectionString,
        string? autoMapperLicenseKey)
    {
        // SingleQuery задано явно: Include кількох колекцій виконується одним SQL-запитом (eager loading)
        services.AddDbContext<CatalogDbContext>(o => o.UseSqlServer(connectionString,
            sql => sql.UseQuerySplittingBehavior(QuerySplittingBehavior.SingleQuery)));
        services.AddScoped<IUnitOfWork, UnitOfWork>();

        // Лаб. 06: сервіси Лаб. 03 загорнуто в декоратори з дворівневим кешем (L1 пам'ять → L2 Redis → БД).
        // IMemoryCache (з SizeLimit) та IDistributedCache реєструються в Program.cs.
        services.AddScoped<HotelService>();
        services.AddScoped<RoomTypeService>();
        services.AddScoped<AmenityService>();
        services.AddScoped<CachedHotelService>();
        services.AddScoped<CachedRoomTypeService>();
        // Лаб. 07: бізнес-метрики — ще один декоратор поверх кешу: IHotelService → метрики → кеш → БД
        services.AddSingleton<CatalogMetrics>();
        // Лаб. 08: публікація подій після збереження: IHotelService → метрики → події → кеш → БД
        services.AddScoped<PublishingHotelService>();
        services.AddScoped<PublishingRoomTypeService>();
        services.AddScoped<IHotelService, MeteredHotelService>();
        services.AddScoped<IRoomTypeService, MeteredRoomTypeService>();
        services.AddScoped<IAmenityService, CachedAmenityService>();
        services.AddSingleton<CacheMetrics>();
        services.AddSingleton<ITwoLevelCache, TwoLevelCache>();

        services.AddAutoMapper(cfg =>
        {
            cfg.LicenseKey = autoMapperLicenseKey;
            cfg.AddProfile<CatalogProfile>();
        });

        services.AddValidatorsFromAssemblyContaining<CreateHotelDtoValidator>();
        return services;
    }

    /// <summary>
    /// Застосувати міграції (MigrateAsync) і, якщо дозволено, виконати програмний сідінг.
    /// Обидві операції ідемпотентні; сідінг вимикається в production (Database:Seed=false).
    /// </summary>
    public static async Task MigrateAndSeedCatalogAsync(this IServiceProvider services, bool seed, ILogger logger,
        CancellationToken ct = default)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await db.Database.MigrateAsync(ct);
                break;
            }
            catch (Microsoft.Data.SqlClient.SqlException ex) when (attempt < 20)
            {
                logger.LogWarning("Database is not ready yet (attempt {Attempt}): {Error}", attempt, ex.Message);
                await Task.Delay(TimeSpan.FromSeconds(3), ct);
            }
        }

        logger.LogInformation("Catalog migrations applied");
        if (seed) await DbInitializer.SeedAsync(db, logger, ct);
    }
}
