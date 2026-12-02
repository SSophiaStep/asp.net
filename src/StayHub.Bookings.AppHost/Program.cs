// =====================================================================
// .NET Aspire AppHost: мікросервіси StayHub + SQL Server однією командою
//   dotnet run --project src/StayHub.Bookings.AppHost
//
//   booking-api  (Лаб. 02, ADO.NET + Dapper)  → база StayHub_Booking   (скрипти Лаб. 01)
//   catalog-api  (Лаб. 03, EF Core Code-First) → база StayHub_CatalogEf (міграції EF + сідінг)
//   reviews-api  (Лаб. 04, Clean Architecture + CQRS) → MongoDB, база StayHub_Reviews (індекси + сідінг)
//
// Варіант 2 (за замовчуванням): SQL Server у контейнері з volume.
// Варіант 1: існуючий SQL Server — запустіть з UseExistingDatabase=true; рядки підключення
//   ConnectionStrings:BookingDb / ConnectionStrings:CatalogDb беруться з appsettings.json AppHost.
// Імена ресурсів = імена рядків підключення в API, тому код API не змінюється.
// =====================================================================

var builder = DistributedApplication.CreateBuilder(args);

var useExistingDatabase = bool.TryParse(builder.Configuration["UseExistingDatabase"], out var useExisting) && useExisting;

if (useExistingDatabase)
{
    var bookingDb = builder.AddConnectionString("BookingDb");
    var catalogDb = builder.AddConnectionString("CatalogDb");

    builder.AddProject<Projects.StayHub_Bookings_Api>("booking-api")
        .WithReference(bookingDb)
        .WithEnvironment("Database__InitializeOnStartup", "false")
        .WithExternalHttpEndpoints();

    builder.AddProject<Projects.StayHub_Catalog_Api>("catalog-api")
        .WithReference(catalogDb)
        .WithExternalHttpEndpoints();

    // MongoDB: рядок підключення ConnectionStrings:ReviewsDb з appsettings.json AppHost
    builder.AddProject<Projects.StayHub_Reviews_WebApi>("reviews-api")
        .WithReference(builder.AddConnectionString("ReviewsDb"))
        .WithExternalHttpEndpoints();
}
else
{
    var sql = builder.AddSqlServer("sql")
        .WithDataVolume("stayhub-booking-sqldata")
        .WithLifetime(ContainerLifetime.Persistent);

    var bookingDb = sql.AddDatabase("BookingDb", databaseName: "StayHub_Booking");
    var catalogDb = sql.AddDatabase("CatalogDb", databaseName: "StayHub_CatalogEf");

    builder.AddProject<Projects.StayHub_Bookings_Api>("booking-api")
        .WithReference(bookingDb)
        .WaitFor(bookingDb)
        .WithEnvironment("Database__InitializeOnStartup", "true")
        .WithExternalHttpEndpoints();

    // EF Core: API сам застосовує міграції (MigrateAsync) і сідінг під час старту
    builder.AddProject<Projects.StayHub_Catalog_Api>("catalog-api")
        .WithReference(catalogDb)
        .WaitFor(catalogDb)
        .WithExternalHttpEndpoints();

    // MongoDB у контейнері; API створює індекси й сідить дані (IHostedService)
    var mongo = builder.AddMongoDB("mongo")
        .WithDataVolume("stayhub-reviews-mongodata")
        .WithLifetime(ContainerLifetime.Persistent);
    var reviewsDb = mongo.AddDatabase("ReviewsDb", databaseName: "StayHub_Reviews");

    builder.AddProject<Projects.StayHub_Reviews_WebApi>("reviews-api")
        .WithReference(reviewsDb)
        .WaitFor(reviewsDb)
        .WithExternalHttpEndpoints();
}

builder.Build().Run();
