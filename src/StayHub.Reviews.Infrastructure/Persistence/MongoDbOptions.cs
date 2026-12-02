namespace StayHub.Reviews.Infrastructure.Persistence;

/// <summary>Секція "MongoDb" в appsettings.{Environment}.json.</summary>
public sealed class MongoDbOptions
{
    public const string SectionName = "MongoDb";

    /// <summary>Пул і таймаути задаються в рядку: ?maxPoolSize=50&amp;serverSelectionTimeoutMS=5000</summary>
    public string ConnectionString { get; set; } = "mongodb://localhost:27017/?maxPoolSize=50&serverSelectionTimeoutMS=5000";

    public string DatabaseName { get; set; } = "StayHub_Reviews";

    /// <summary>Створювати індекси й наповнювати колекції під час старту.</summary>
    public bool InitializeOnStartup { get; set; } = true;

    /// <summary>Програмний сідінг (вимикається в production).</summary>
    public bool Seed { get; set; } = true;
}
