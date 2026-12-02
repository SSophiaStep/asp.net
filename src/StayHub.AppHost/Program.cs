// =====================================================================
// .NET Aspire AppHost — оркестрація платформи StayHub однією командою:
//   dotnet run --project src/StayHub.AppHost
//
//   SQL Server (контейнер, volume)  ── BookingDb (StayHub_Booking)    ── bookings-api (Лаб. 02, ADO.NET + Dapper)
//                                   └─ CatalogDb (StayHub_CatalogEf)  ── catalog-api  (Лаб. 03, EF Core)
//   MongoDB    (контейнер, volume)  ── ReviewsDb (StayHub_Reviews)    ── reviews-api  (Лаб. 04, Clean Architecture)
//   Redis (Лаб. 06) — кеш; RabbitMQ "messaging" (Лаб. 08) — події catalog-api → bookings-api, reviews-api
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

// ---------- Лаб. 06: Redis — розподілений кеш (L2) для catalog-api і кеш агрегованих відповідей Aggregator.
// Рядок підключення передається як ConnectionStrings__redis; дані зберігаються у volume між перезапусками.
var redis = builder.AddRedis("redis")
    .WithDataVolume("stayhub-redis-data")
    .WithLifetime(ContainerLifetime.Persistent);

// ---------- Лаб. 08: RabbitMQ — брокер інтеграційних подій. Volume зберігає черги й persistent-повідомлення
// між перезапусками; Management UI (порт 15672) — моніторинг exchanges, черг і DLQ. Облікові дані генерує Aspire.
var rabbit = builder.AddRabbitMQ("messaging")
    .WithDataVolume("stayhub-rabbitmq-data")
    .WithManagementPlugin()
    .WithLifetime(ContainerLifetime.Persistent);

// ---------- Мікросервіси Лаб. 02–04: рядок підключення → ConnectionStrings:<ім'я бази>.
// Лаб. 06: кожен сервіс має другий endpoint "grpc" (лише HTTP/2, h2c) — порт передається змінною GRPC_PORT.
var bookings = builder.AddProject<Projects.StayHub_Bookings_Api>("bookings-api")
    .WithHttpEndpoint(name: "grpc", env: "GRPC_PORT")
    .WithReference(rabbit).WaitFor(rabbit)                       // Лаб. 08: споживає bookings.catalog-sync
    .WithReference(bookingDb)
    .WithEnvironment("Database__InitializeOnStartup", useExistingDatabase ? "false" : "true")
    .WithHttpHealthCheck("/health");

var catalog = builder.AddProject<Projects.StayHub_Catalog_Api>("catalog-api")
    .WithHttpEndpoint(name: "grpc", env: "GRPC_PORT")
    .WithReference(catalogDb)
    .WithReference(redis).WaitFor(redis)                         // L2-кеш каталогу
    .WithReference(rabbit).WaitFor(rabbit)                       // Лаб. 08: публікує події catalog-events
    .WithHttpHealthCheck("/health");

var reviews = builder.AddProject<Projects.StayHub_Reviews_WebApi>("reviews-api")
    .WithHttpEndpoint(name: "grpc", env: "GRPC_PORT")
    .WithReference(rabbit).WaitFor(rabbit)                       // Лаб. 08: споживає reviews.catalog-sync
    .WithReference(reviewsDb)
    .WithHttpHealthCheck("/health");

if (!useExistingDatabase)
{
    bookings.WaitFor(bookingDb);                                // сервіс не стартує, доки база не готова
    catalog.WaitFor(catalogDb);
    reviews.WaitFor(reviewsDb);
}

// ---------- Aggregator: gRPC-клієнт трьох сервісів (посилання дають service discovery, зокрема endpoint "grpc")
var aggregator = builder.AddProject<Projects.StayHub_Aggregator>("aggregator")
    .WithReference(bookings).WithReference(catalog).WithReference(reviews)
    .WithReference(redis).WaitFor(redis)                         // кеш агрегованих відповідей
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
