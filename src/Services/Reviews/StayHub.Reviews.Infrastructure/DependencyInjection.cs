using Microsoft.Extensions.Options;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using StayHub.Reviews.Application.Common.Interfaces;
using StayHub.Reviews.Domain.Interfaces;
using StayHub.Reviews.Infrastructure.Persistence;
using StayHub.Reviews.Infrastructure.Seeding;

namespace StayHub.Reviews.Infrastructure;

public static class DependencyInjection
{
    /// <summary>MongoDB: мапінг, опції, контекст, репозиторії, запити, індекси, сідінг, health check.</summary>
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration config)
    {
        MongoMappings.Register();

        services.Configure<MongoDbOptions>(config.GetSection(MongoDbOptions.SectionName));
        services.PostConfigure<MongoDbOptions>(o =>
        {
            // Aspire передає ConnectionStrings__ReviewsDb — він має пріоритет над секцією MongoDb
            var aspire = config.GetConnectionString("ReviewsDb");
            if (string.IsNullOrWhiteSpace(aspire)) return;
            o.ConnectionString = aspire;
            var dbFromUrl = new MongoDB.Driver.MongoUrl(aspire).DatabaseName;   // .../StayHub_Reviews?authSource=admin
            if (!string.IsNullOrWhiteSpace(dbFromUrl)) o.DatabaseName = dbFromUrl;
        });

        services.AddSingleton<MongoDbContext>();
        services.AddScoped<IReviewRepository, ReviewRepository>();
        services.AddScoped<IDiscussionRepository, DiscussionRepository>();
        services.AddScoped<IMessageRepository, MessageRepository>();
        services.AddScoped<IReviewQueries, ReviewQueries>();
        services.AddScoped<IDiscussionQueries, DiscussionQueries>();

        services.AddScoped<IDataSeeder, ReviewSeeder>();
        services.AddScoped<IDataSeeder, DiscussionSeeder>();
        services.AddHostedService<IndexCreationService>();          // спочатку індекси
        services.AddHostedService<DataSeedingHostedService>();      // потім дані

        services.AddScoped<Messaging.HotelRenamedHandler>();          // Лаб. 08: обробник події Каталогу

        // Лаб. 07: легка перевірка (ping) через той самий MongoClient; тег "ready" → /health/ready
        services.AddHealthChecks().AddMongoDb(
            sp => sp.GetRequiredService<MongoDbContext>().Client,
            sp => sp.GetRequiredService<IOptions<MongoDbOptions>>().Value.DatabaseName,
            name: "reviews-db",
            failureStatus: HealthStatus.Unhealthy,
            tags: ["database", "mongodb", "ready"],
            timeout: TimeSpan.FromSeconds(5));
        return services;
    }
}
