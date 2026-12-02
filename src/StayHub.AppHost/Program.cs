// =====================================================================
// .NET Aspire AppHost — оркестрація платформи StayHub однією командою:
//   dotnet run --project src/StayHub.AppHost
//
//   SQL Server (контейнер, volume)  ── BookingDb (StayHub_Booking)    ── bookings-api (Лаб. 02, ADO.NET + Dapper)
//                                   └─ CatalogDb (StayHub_CatalogEf)  ── catalog-api  (Лаб. 03, EF Core)
//   MongoDB    (контейнер, volume)  ── ReviewsDb (StayHub_Reviews)    ── reviews-api  (Лаб. 04, Clean Architecture)
//   Redis (Лаб. 06) — кеш; RabbitMQ "messaging" (Лаб. 08) — події catalog-api → bookings-api, reviews-api
//   SQL Server  ── IdentityDb (StayHub_Identity)         ── auth-service   (Лаб. 09, Ч. 1: ASP.NET Identity + JWT)
//   SQL Server "identityserver-sql" ── IdentityServerDb    ── identityserver (Лаб. 09, Ч. 2: Duende IdentityServer, порт 5400)
//   Keycloak (контейнер, volume, порт 8080)               ── realm DevRealmDrivers (Лаб. 09, Ч. 3: створює Pulumi, infra/keycloak)
//   payments-api (заглушка, Лаб. 09)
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

IResourceBuilder<IResourceWithConnectionString> bookingDb, catalogDb, reviewsDb, identityDb, identityServerDb;
if (useExistingDatabase)
{
    bookingDb = builder.AddConnectionString("BookingDb");
    catalogDb = builder.AddConnectionString("CatalogDb");
    reviewsDb = builder.AddConnectionString("ReviewsDb");
    identityDb = builder.AddConnectionString("IdentityDb");
    identityServerDb = builder.AddConnectionString("IdentityServerDb");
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
    // Лаб. 09, Ч. 1: окрема база Identity (користувачі, ролі, refresh tokens) — ізольована від бізнес-даних
    identityDb = sql.AddDatabase("IdentityDb", databaseName: "StayHub_Identity");

    // Лаб. 09, Ч. 2: IdentityServer — ОКРЕМИЙ SQL Server (ізоляція безпеки від бізнес-мікросервісів)
    identityServerDb = builder.AddSqlServer("identityserver-sql", sqlPassword)
        .WithDataVolume("stayhub-identityserver-sqldata")
        .WithLifetime(ContainerLifetime.Persistent)
        .AddDatabase("IdentityServerDb", databaseName: "StayHub_IdentityServer");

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

// ---------- Лаб. 09: секрети автентифікації — параметри-секрети (генеруються один раз і зберігаються в user secrets AppHost;
// значення видно в Dashboard → Parameters). У репозиторії секретів немає.
var jwtSecret = builder.AddParameter("jwt-secret", new GenerateParameterDefault { MinLength = 64, Special = false }, secret: true, persist: true);
var devPassword = builder.AddParameter("dev-password",                    // пароль admin (Auth Service) і демо-користувачів alice / bob (IdentityServer)
    new GenerateParameterDefault { MinLength = 16, MinLower = 2, MinUpper = 2, MinNumeric = 2, MinSpecial = 1 }, secret: true, persist: true);
var postmanSecret = builder.AddParameter("postman-client-secret", new GenerateParameterDefault { MinLength = 32, Special = false }, secret: true, persist: true);
var aggregatorSecret = builder.AddParameter("aggregator-client-secret", new GenerateParameterDefault { MinLength = 32, Special = false }, secret: true, persist: true);
var keycloakAdminPassword = builder.AddParameter("keycloak-admin-password", new GenerateParameterDefault { MinLength = 16, Special = false }, secret: true, persist: true);

// ---------- Лаб. 09, Ч. 3: Keycloak (Aspire.Hosting.Keycloak): контейнер, volume (realm і користувачі між перезапусками),
// Admin Console http://localhost:8080 (admin / keycloak-admin-password). Realm DevRealmDrivers створює Pulumi (infra/keycloak).
var keycloak = builder.AddKeycloak("keycloak", 8080, adminPassword: keycloakAdminPassword)
    .WithDataVolume("stayhub-keycloak-data")
    .WithLifetime(ContainerLifetime.Persistent);

// ---------- Лаб. 09, Ч. 1: Auth Service (ASP.NET Identity + JWT)
var authService = builder.AddProject<Projects.StayHub_AuthService>("auth-service")
    .WithReference(identityDb)
    .WithEnvironment("Jwt__SecretKey", jwtSecret)
    .WithEnvironment("Admin__Password", devPassword)
    .WithHttpHealthCheck("/health");

// ---------- Лаб. 09, Ч. 2: Duende IdentityServer (порт 5400 — issuer http://localhost:5400)
var identityServer = builder.AddProject<Projects.StayHub_IdentityServer>("identityserver")
    .WithEndpoint("http", e => e.Port = 5400)
    .WithExternalHttpEndpoints()
    .WithReference(identityServerDb)
    .WithEnvironment("Clients__Postman__Secret", postmanSecret)
    .WithEnvironment("Clients__Aggregator__Secret", aggregatorSecret)
    .WithEnvironment("Seed__DemoPassword", devPassword)
    .WithHttpHealthCheck("/health");

if (!useExistingDatabase)
{
    authService.WaitFor(identityDb);
    identityServer.WaitFor(identityServerDb);
}

// Кожен ресурсний сервер приймає JWT трьох видавців: секрет Auth Service, Authority IdentityServer, Keycloak (service discovery)
IResourceBuilder<ProjectResource> Secured(IResourceBuilder<ProjectResource> project) => project
    .WithEnvironment("Jwt__SecretKey", jwtSecret)
    .WithEnvironment("IdentityServer__Authority", identityServer.GetEndpoint("http"))
    .WithReference(keycloak);

Secured(authService);

// ---------- Мікросервіси Лаб. 02–04: рядок підключення → ConnectionStrings:<ім'я бази>.
// Лаб. 06: кожен сервіс має другий endpoint "grpc" (лише HTTP/2, h2c) — порт передається змінною GRPC_PORT.
var bookings = Secured(builder.AddProject<Projects.StayHub_Bookings_Api>("bookings-api"))
    .WithHttpEndpoint(name: "grpc", env: "GRPC_PORT")
    .WithReference(rabbit).WaitFor(rabbit)                       // Лаб. 08: споживає bookings.catalog-sync
    .WithReference(bookingDb)
    .WithEnvironment("Database__InitializeOnStartup", useExistingDatabase ? "false" : "true")
    .WithHttpHealthCheck("/health");

var catalog = Secured(builder.AddProject<Projects.StayHub_Catalog_Api>("catalog-api"))
    .WithHttpEndpoint(name: "grpc", env: "GRPC_PORT")
    .WithReference(catalogDb)
    .WithReference(redis).WaitFor(redis)                         // L2-кеш каталогу
    .WithReference(rabbit).WaitFor(rabbit)                       // Лаб. 08: публікує події catalog-events
    .WithHttpHealthCheck("/health");

var reviews = Secured(builder.AddProject<Projects.StayHub_Reviews_WebApi>("reviews-api"))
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

// ---------- Лаб. 09: payments-api — заглушка (доступ лише admin за permissions)
var payments = Secured(builder.AddProject<Projects.StayHub_Payments_Api>("payments-api"))
    .WithHttpHealthCheck("/health");

// ---------- Aggregator: gRPC-клієнт трьох сервісів (посилання дають service discovery, зокрема endpoint "grpc")
var aggregator = Secured(builder.AddProject<Projects.StayHub_Aggregator>("aggregator"))
    .WithEnvironment("ServiceClient__ClientSecret", aggregatorSecret)   // Лаб. 09: Client Credentials (aggregator_service)
    .WithReference(bookings).WithReference(catalog).WithReference(reviews)
    .WithReference(redis).WaitFor(redis)                         // кеш агрегованих відповідей
    .WaitFor(bookings).WaitFor(catalog).WaitFor(reviews)
    .WithHttpHealthCheck("/health");

// ---------- API Gateway: єдина точка входу на фіксованому порту 5000
Secured(builder.AddProject<Projects.StayHub_ApiGateway>("gateway"))
    .WithEndpoint("http", e => e.Port = 5000)
    .WithExternalHttpEndpoints()
    .WithReference(bookings).WithReference(catalog).WithReference(reviews)
    .WithReference(aggregator)
    .WithReference(authService).WithReference(payments)                  // Лаб. 09: /auth/**, /users/**, /api/payments/**
    .WaitFor(aggregator).WaitFor(authService)
    .WithHttpHealthCheck("/health");

builder.Build().Run();
