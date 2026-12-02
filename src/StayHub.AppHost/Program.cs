// =====================================================================
// .NET Aspire AppHost — оркестрація платформи StayHub однією командою:
//   dotnet run --project src/StayHub.AppHost
//
//   SQL Server (контейнер, volume)  ── BookingDb (StayHub_Booking)    ── bookings-api (Лаб. 02, ADO.NET + Dapper)
//                                   └─ CatalogDb (StayHub_CatalogEf)  ── catalog-api  (Лаб. 03, EF Core)
//   MongoDB    (контейнер, volume)  ── ReviewsDb (StayHub_Reviews)    ── reviews-api  (Лаб. 04, Clean Architecture)
//   aggregator  → bookings-api, catalog-api, reviews-api   (Aggregator Pattern)
//   gateway     → усі сервіси + aggregator, порт 5000       (YARP, єдина точка входу)
//
// Порядок старту (WaitFor): бази → сервіси → aggregator → gateway.
// Імена ресурсів (bookings-api, catalog-api, ...) — логічні адреси для service discovery.
// Імена баз (BookingDb, CatalogDb, ReviewsDb) = імена рядків підключення в сервісах → код сервісів не змінюється.
//
// Варіант з існуючими серверами БД: UseExistingDatabase=true (рядки підключення — appsettings.json AppHost).
// Тут немає бізнес-логіки — лише опис ресурсів і зв'язків між ними.
// =====================================================================

var builder = DistributedApplication.CreateBuilder(args);

var useExistingDatabase = bool.TryParse(builder.Configuration["UseExistingDatabase"], out var useExisting) && useExisting;

IResourceBuilder<IResourceWithConnectionString> bookingDb, catalogDb, reviewsDb;
if (useExistingDatabase)
{
    bookingDb = builder.AddConnectionString("BookingDb");
    catalogDb = builder.AddConnectionString("CatalogDb");
    reviewsDb = builder.AddConnectionString("ReviewsDb");
}
else
{
    // Пароль — параметр-секрет (user secrets: Parameters:sql-password), а не значення в коді.
    // Якщо секрету ще немає, Dashboard попросить ввести його під час першого запуску.
    var sqlPassword = builder.AddParameter("sql-password", secret: true);

    var sql = builder.AddSqlServer("sql", sqlPassword)
        .WithDataVolume("stayhub-booking-sqldata")              // дані зберігаються між перезапусками
        .WithLifetime(ContainerLifetime.Persistent);
    bookingDb = sql.AddDatabase("BookingDb", databaseName: "StayHub_Booking");
    catalogDb = sql.AddDatabase("CatalogDb", databaseName: "StayHub_CatalogEf");

    var mongo = builder.AddMongoDB("mongo")
        .WithDataVolume("stayhub-reviews-mongodata")
        .WithLifetime(ContainerLifetime.Persistent);
    reviewsDb = mongo.AddDatabase("ReviewsDb", databaseName: "StayHub_Reviews");
}

// ---------- Мікросервіси Лаб. 02–04: рядок підключення → ConnectionStrings:<ім'я бази>
var bookings = builder.AddProject<Projects.StayHub_Bookings_Api>("bookings-api")
    .WithReference(bookingDb)
    .WithEnvironment("Database__InitializeOnStartup", useExistingDatabase ? "false" : "true")
    .WithHttpHealthCheck("/health");

var catalog = builder.AddProject<Projects.StayHub_Catalog_Api>("catalog-api")
    .WithReference(catalogDb)
    .WithHttpHealthCheck("/health");

var reviews = builder.AddProject<Projects.StayHub_Reviews_WebApi>("reviews-api")
    .WithReference(reviewsDb)
    .WithHttpHealthCheck("/health");

if (!useExistingDatabase)
{
    bookings.WaitFor(bookingDb);                                // сервіс не стартує, доки база не готова
    catalog.WaitFor(catalogDb);
    reviews.WaitFor(reviewsDb);
}

// ---------- Aggregator: опитує три сервіси (посилання дають service discovery за іменами)
var aggregator = builder.AddProject<Projects.StayHub_Aggregator>("aggregator")
    .WithReference(bookings).WithReference(catalog).WithReference(reviews)
    .WaitFor(bookings).WaitFor(catalog).WaitFor(reviews)
    .WithHttpHealthCheck("/health");

// ---------- API Gateway: єдина точка входу на фіксованому порту 5000
builder.AddProject<Projects.StayHub_ApiGateway>("gateway")
    .WithEndpoint("http", e => e.Port = 5000)
    .WithExternalHttpEndpoints()
    .WithReference(bookings).WithReference(catalog).WithReference(reviews)
    .WithReference(aggregator)
    .WaitFor(aggregator)
    .WithHttpHealthCheck("/health");

builder.Build().Run();
