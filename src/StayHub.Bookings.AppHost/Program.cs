// =====================================================================
// .NET Aspire AppHost: API + база даних однією командою
//   dotnet run --project src/StayHub.Bookings.AppHost
//
// Варіант 2 (за замовчуванням): SQL Server у контейнері. База StayHub_Booking
//   створюється Aspire, а схему/процедури/seed з Лаб. 01 застосовує API під час
//   старту (Database__InitializeOnStartup=true). Дані зберігаються у volume.
// Варіант 1: існуюча БД з Лаб. 01 — запустіть з UseExistingDatabase=true
//   і рядком підключення ConnectionStrings:BookingDb в appsettings.json AppHost:
//   dotnet run --project src/StayHub.Bookings.AppHost -- --UseExistingDatabase=true
// Ім'я ресурсу "BookingDb" = ім'я рядка підключення в API, тому код API не змінюється.
// =====================================================================

var builder = DistributedApplication.CreateBuilder(args);

var useExistingDatabase = bool.TryParse(builder.Configuration["UseExistingDatabase"], out var useExisting) && useExisting;

if (useExistingDatabase)
{
    var bookingDb = builder.AddConnectionString("BookingDb");

    builder.AddProject<Projects.StayHub_Bookings_Api>("booking-api")
        .WithReference(bookingDb)
        .WithEnvironment("Database__InitializeOnStartup", "false")
        .WithExternalHttpEndpoints();
}
else
{
    var sql = builder.AddSqlServer("sql")
        .WithDataVolume("stayhub-booking-sqldata")
        .WithLifetime(ContainerLifetime.Persistent);

    var bookingDb = sql.AddDatabase("BookingDb", databaseName: "StayHub_Booking");

    builder.AddProject<Projects.StayHub_Bookings_Api>("booking-api")
        .WithReference(bookingDb)
        .WaitFor(bookingDb)
        .WithEnvironment("Database__InitializeOnStartup", "true")
        .WithExternalHttpEndpoints();
}

builder.Build().Run();
