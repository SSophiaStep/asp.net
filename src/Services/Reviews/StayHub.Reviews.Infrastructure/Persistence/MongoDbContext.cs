using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;
using StayHub.Reviews.Domain.Entities;

namespace StayHub.Reviews.Infrastructure.Persistence;

/// <summary>
/// Контекст MongoDB (Singleton: MongoClient потокобезпечний і тримає пул з'єднань).
/// Надає IMongoCollection&lt;T&gt; для всіх доменних сутностей — колекції з Лаб. 01.
/// </summary>
public sealed class MongoDbContext
{
    public const string ReviewsCollection = "reviews";
    public const string DiscussionsCollection = "discussions";
    public const string MessagesCollection = "messages";

    public MongoDbContext(IOptions<MongoDbOptions> options)
    {
        MongoMappings.Register();                       // до першого звернення до БД
        var settings = MongoClientSettings.FromConnectionString(options.Value.ConnectionString);
        // Лаб. 05: кожна команда драйвера → span OpenTelemetry (видно в trace поруч із HTTP-запитом)
        settings.ClusterConfigurator = cb => cb.Subscribe(
            new MongoDB.Driver.Core.Extensions.DiagnosticSources.DiagnosticsActivityEventSubscriber(
                new MongoDB.Driver.Core.Extensions.DiagnosticSources.InstrumentationOptions { CaptureCommandText = true }));
        Client = new MongoClient(settings);
        Database = Client.GetDatabase(options.Value.DatabaseName);
    }

    public IMongoClient Client { get; }
    public IMongoDatabase Database { get; }

    public IMongoCollection<Review> Reviews => Database.GetCollection<Review>(ReviewsCollection);
    public IMongoCollection<Discussion> Discussions => Database.GetCollection<Discussion>(DiscussionsCollection);
    public IMongoCollection<Message> Messages => Database.GetCollection<Message>(MessagesCollection);

    /// <summary>«Сирий» доступ для aggregation pipeline з проєкціями в DTO.</summary>
    public IMongoCollection<BsonDocument> Raw(string name) => Database.GetCollection<BsonDocument>(name);
}
