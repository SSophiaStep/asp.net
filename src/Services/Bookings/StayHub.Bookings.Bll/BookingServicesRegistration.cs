using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StayHub.Bookings.Bll.Abstractions;
using StayHub.Bookings.Bll.Events;
using StayHub.Bookings.Dal.Repositories;
using StayHub.Bookings.Bll.Metrics;
using StayHub.Bookings.Bll.Mapping;
using StayHub.Bookings.Bll.Services;
using StayHub.Bookings.Dal;
using StayHub.Bookings.Dal.Abstractions;
using StayHub.Bookings.Dal.Infrastructure;

namespace StayHub.Bookings.Bll;

public static class BookingServicesRegistration
{
    /// <summary>
    /// Реєструє BLL і DAL. Unit of Work — Scoped: один екземпляр і одне з'єднання на HTTP-запит;
    /// DI-контейнер викликає DisposeAsync наприкінці запиту (з'єднання повертається в пул).
    /// </summary>
    public static IServiceCollection AddBookingServices(this IServiceCollection services, string connectionString,
        string? autoMapperLicenseKey)
    {
        services.AddScoped<IUnitOfWork>(_ => new UnitOfWork(connectionString));

        // Лаб. 08: обробники подій Каталогу (scope повідомлення) і репозиторій синхронізації копій
        services.AddSingleton(_ => new CatalogSyncRepository(connectionString));
        services.AddScoped<RoomTypePriceChangedHandler>();
        services.AddScoped<HotelRenamedHandler>();

        services.TryAddScoped<ICurrentUser, SystemCurrentUser>();      // Лаб. 09: Api перевизначає реалізацією з claims JWT
        services.AddScoped<IGuestService, GuestService>();
        services.AddScoped<IRoomService, RoomService>();
        // Лаб. 07: бізнес-метрики — декоратори над сервісами Лаб. 02 (логіка не змінюється)
        services.AddSingleton<BookingMetrics>();
        services.AddScoped<BookingService>();
        services.AddScoped<PaymentService>();
        services.AddScoped<IBookingService, MeteredBookingService>();
        services.AddScoped<IPaymentService, MeteredPaymentService>();

        services.AddAutoMapper(cfg =>
        {
            cfg.LicenseKey = autoMapperLicenseKey;
            cfg.AddProfile<BookingProfile>();
        });

        return services;
    }

    /// <summary>Розгорнути БД скриптами Лаб. 01 (схема, процедури, seed) — для порожньої БД у контейнері Aspire.</summary>
    public static Task InitializeBookingDatabaseAsync(string connectionString, ILogger logger, CancellationToken ct = default)
        => DatabaseInitializer.InitializeAsync(connectionString, logger, ct);
}
