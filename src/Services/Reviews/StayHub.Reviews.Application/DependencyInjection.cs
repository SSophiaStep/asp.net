using System.Reflection;
using FluentValidation;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using StayHub.Reviews.Application.Common.Behaviors;

namespace StayHub.Reviews.Application;

public static class DependencyInjection
{
    /// <summary>MediatR (обробники + Pipeline Behaviors), валідатори FluentValidation, AutoMapper.</summary>
    public static IServiceCollection AddApplication(this IServiceCollection services, IConfiguration config)
    {
        var assembly = Assembly.GetExecutingAssembly();
        var licenseKey = config["LuckyPenny:LicenseKey"];
        if (string.IsNullOrWhiteSpace(licenseKey)) licenseKey = null;   // порожній ключ = режим розробки (лише попередження в лог)

        services.AddMediatR(cfg =>
        {
            cfg.LicenseKey = licenseKey;
            cfg.RegisterServicesFromAssembly(assembly);
            cfg.AddOpenBehavior(typeof(TracingBehavior<,>));              // 0 — span на весь запит (Лаб. 05)
            cfg.AddOpenBehavior(typeof(MetricsBehavior<,>));              // 0' — тривалість і бізнес-лічильники (Лаб. 07)
            cfg.AddOpenBehavior(typeof(LoggingBehavior<,>));              // 1
            cfg.AddOpenBehavior(typeof(UnhandledExceptionBehavior<,>));   // 2
            cfg.AddOpenBehavior(typeof(ValidationBehavior<,>));           // 3
            cfg.AddOpenBehavior(typeof(PerformanceBehavior<,>));          // 4 — біля обробника
        });

        services.AddSingleton<ReviewMetrics>();                           // Лаб. 07
        services.AddValidatorsFromAssembly(assembly);

        services.AddAutoMapper(cfg =>
        {
            cfg.LicenseKey = licenseKey;
            cfg.AddMaps(assembly);
        });

        return services;
    }
}
