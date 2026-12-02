# StayHub — система бронювання готелів (мікросервіси на .NET)

## Лабораторні роботи в репозиторії

| № | Тема | Гілка | Документація |
|---|---|---|---|
| 01 | Проєктування баз даних для мікросервісної архітектури (3 БД: Booking, Catalog, Reviews) | `lab-01` | [docs/lab-01/README.md](docs/lab-01/README.md) |
| 02 | Booking API: тришарова архітектура на ADO.NET та Dapper + .NET Aspire | `lab-02` | [docs/lab-02/README.md](docs/lab-02/README.md) |
| 03 | **Catalog API: тришарова архітектура на EF Core (Code-First)** | `lab-03` | цей файл (нижче) |

---

# Лаб. 03 — StayHub.Catalog: EF Core Code-First

**Практичне заняття № 03.** ASP.NET. Тришарова архітектура на базі Entity Framework Core.

Мікросервіс **«Каталог готелів»** побудовано на реляційній базі Проєкту №2 з Лаб. 01. Схему тепер генерують **міграції EF Core** з моделей і Fluent API.

Що в ньому є:
- Async Generic Repository і три специфічні репозиторії: **eager**, **explicit** і **LINQ для M:N**;
- Unit of Work;
- DTO + AutoMapper;
- Specification pattern (Ardalis.Specification);
- пагінація, фільтрація й сортування на рівні SQL;
- DataAnnotations + FluentValidation;
- ProblemDetails;
- Serilog.

## Зміст

1. [Як запустити](#1-як-запустити)
2. [Міграції](#2-міграції)
3. [Схема рішення](#3-схема-рішення)
4. [Модель і Fluent API](#4-модель-і-fluent-api)
5. [DAL: репозиторії, Unit of Work, специфікації](#5-dal-репозиторії-unit-of-work-специфікації)
6. [BLL, валідація, обробка помилок, логування](#6-bll-валідація-обробка-помилок-логування)
7. [API й приклади запитів](#7-api-й-приклади-запитів)
8. [Тести й самоперевірка](#8-тести-й-самоперевірка)

---

## 1. Як запустити

Потрібно: .NET SDK 8, Docker Desktop, інструмент `dotnet-ef`.

```powershell
dotnet tool install --global dotnet-ef --version 8.*      # один раз

git checkout lab-03
dotnet build
dotnet run --project src/StayHub.Bookings.AppHost         # Aspire: SQL Server + booking-api + catalog-api
```

У Aspire Dashboard з'являться ресурси `sql`, `BookingDb`, `CatalogDb`, `booking-api` і `catalog-api`. Відкрийте URL **catalog-api** і додайте `/swagger`.

Під час старту `catalog-api` виконує `Database.MigrateAsync()`, а потім **програмний сідінг** (`DbInitializer`). Обидва кроки ідемпотентні.

**Без Aspire** (SQL Server з `docker compose` Лаб. 01 на `localhost:1433`):

```powershell
docker compose up -d sqlserver
dotnet run --project src/StayHub.Catalog.Api              # http://localhost:5090/swagger
```

**Конфігурація** (`src/StayHub.Catalog.Api/appsettings.json` або змінні оточення):

| Ключ | Змінна оточення | За замовчуванням | Призначення |
|---|---|---|---|
| `ConnectionStrings:CatalogDb` | `ConnectionStrings__CatalogDb` | `localhost,1433 / StayHub_CatalogEf` | рядок підключення (Aspire передає автоматично) |
| `Database:MigrateOnStartup` | `Database__MigrateOnStartup` | `true` | застосувати міграції під час старту |
| `Database:Seed` | `Database__Seed` | `true` | програмний сідінг; у `Production` вимикається завжди |
| `AutoMapper:LicenseKey` | `AutoMapper__LicenseKey` | порожньо | ключ Community-ліцензії AutoMapper 15+ |
| `Serilog:MinimumLevel` | `Serilog__MinimumLevel__Default` | `Information` | рівні логування |

## 2. Міграції

Міграції лежать у `src/StayHub.Catalog.Dal/Migrations`, а згенерований SQL-скрипт — у `src/StayHub.Catalog.Dal/Migrations/Sql/InitialCreate.sql`.

`DbContext` знаходиться в `StayHub.Catalog.Dal`, рядок підключення — у `StayHub.Catalog.Api`. Для `dotnet ef` є також `DesignTimeDbContextFactory`.

```powershell
# створити міграцію
dotnet ef migrations add InitialCreate --project src/StayHub.Catalog.Dal --startup-project src/StayHub.Catalog.Api

# застосувати до бази (або просто запустити API — MigrateAsync під час старту)
dotnet ef database update --project src/StayHub.Catalog.Dal --startup-project src/StayHub.Catalog.Api

# згенерувати SQL-скрипт для перегляду/ручного виконання (ідемпотентний)
dotnet ef migrations script --idempotent --project src/StayHub.Catalog.Dal --startup-project src/StayHub.Catalog.Api `
    -o src/StayHub.Catalog.Dal/Migrations/Sql/InitialCreate.sql
```

**Сідінг у двох режимах:**

| Режим | Де | Що |
|---|---|---|
| модельний (статичний) | `AmenityConfiguration` → `HasData` | довідник 8 зручностей з фіксованими Id; потрапляє в міграцію |
| програмний | `DbInitializer.SeedAsync` після `MigrateAsync()` | 12 готелів, деталі, типи номерів, номери, зв'язки зі зручностями. Перевіряє `Hotels.Any()`, тому повторний запуск не дублює дані. Порядок вставки дотримується FK (довідник → готелі → залежні записи) |

## 3. Схема рішення

```
StayHub.sln
├── src/
│   ├── StayHub.Catalog.Domain   сутності з бізнес-правилами (Hotel, HotelDetail, RoomType, Room, Amenity,
│   │                            RoomTypeAmenity), доменні винятки — без залежності від EF Core
│   ├── StayHub.Catalog.Dal      CatalogDbContext, IEntityTypeConfiguration<T>, Migrations, GenericRepository<T>,
│   │                            HotelRepository (eager), RoomTypeRepository (explicit),
│   │                            RoomTypeAmenityRepository (LINQ M:N), UnitOfWork, DbInitializer
│   ├── StayHub.Catalog.Bll      сервіси, DTO, AutoMapper-профіль, валідатори FluentValidation, специфікації
│   ├── StayHub.Catalog.Api      контролери, глобальний обробник ProblemDetails, Serilog, Swagger
│   ├── StayHub.Bookings.*       мікросервіс Booking з Лаб. 02
│   └── StayHub.Bookings.AppHost Aspire: SQL Server + booking-api + catalog-api
└── tests/
    ├── StayHub.Catalog.Tests    domain, repository/specification (InMemory), service, API (WebApplicationFactory)
    └── StayHub.Bookings.Tests
```

Залежності спрямовані в один бік: **Api → Bll → Dal → Domain**. Контролери не звертаються до `DbContext`, сервіси працюють з EF лише через репозиторії й Unit of Work.

## 4. Модель і Fluent API

```
Hotels 1 ──── 1 HotelDetails          (PK = FK HotelId, CASCADE)
Hotels 1 ──── N RoomTypes             (FK HotelId, RESTRICT; UNIQUE(HotelId, Name))
RoomTypes 1 ── N Rooms                (FK RoomTypeId, RESTRICT; UNIQUE(RoomTypeId, RoomNumber))
RoomTypes N ── M Amenities  через RoomTypeAmenities (PK (RoomTypeId, AmenityId) + AddedAt, IsComplimentary, ExtraCharge)
```

- Кожна сутність має окремий клас `IEntityTypeConfiguration<T>` у `Dal/Configurations`. Усі вони підключаються централізовано: `ApplyConfigurationsFromAssembly` в `OnModelCreating`.
- Задано ключі, `HasMaxLength`, `decimal(18,2)` / `decimal(9,6)`, `datetime2(3)`, `time(0)`, `rowversion` (`IsRowVersion`) і `HasDefaultValueSql("SYSUTCDATETIME()")`.
- **CHECK-обмеження:** `CK_RoomTypes_Price` (`BasePrice > 0`), `CK_Hotels_StarRating`, `CK_RoomTypeAmenities_Charge`, `CK_RoomTypes_BedType`, координати тощо.
- **Унікальні індекси:** `Hotels.Slug`, `Amenities.Code`, `(HotelId, Name)`, `(RoomTypeId, RoomNumber)`.
- **Індекси під запити:** `IX_Hotels_City_Stars`, `IX_RoomTypes_Price_Capacity`, `IX_RoomTypeAmenities_Amenity_AddedAt`, а також фільтрований `IX_Rooms_Active`.
- **Бізнес-правила реалізовано методами сутностей, а не відкритими setter-ами** (як `CatalogItem` в eShop). Ціна передається в конструктор і змінюється лише через `RoomType.ChangePrice()` з перевіркою `> 0`. Інші методи: `Hotel.AddRoomType()` (унікальна назва), `RoomType.AddRoom()`, `RoomType.AddAmenity()` (правило «безкоштовна — без доплати») і `Room.Deactivate()`.
- **M:N через явну проміжну сутність** `RoomTypeAmenity` з власними полями. Автоматичне M:N EF Core не дозволило б зберігати `AddedAt` та ціну зручності.

## 5. DAL: репозиторії, Unit of Work, специфікації

| Репозиторій | Спосіб завантаження | Метод | SQL |
|---|---|---|---|
| `GenericRepository<T>` | — | `GetByIdAsync`, `GetAllAsync`, `AddAsync`, `Update`, `Delete`, `SaveChangesAsync`, `ListAsync(spec)`, `CountAsync(spec)` | — |
| `HotelRepository` | **Eager Loading** | `GetWithDetailsAsync`: `Include(Detail)`, `Include(RoomTypes).ThenInclude(Rooms)`, `…ThenInclude(RoomTypeAmenities).ThenInclude(Amenity)` | **1 запит** (JOIN, SingleQuery) |
| `RoomTypeRepository` | **Explicit Loading** | `GetWithAmenitiesAsync`: тип номера, а потім `Entry().Collection(RoomTypeAmenities).Query().Include(Amenity).LoadAsync()` | **2 запити** |
| `RoomTypeAmenityRepository` | **LINQ to Entities (M:N)** | `GetRecentlyAddedAsync(code, since)` фільтрує й сортує за `AddedAt` проміжної сутності; `GetUsageAsync` робить GROUP BY | 1 запит |

**Unit of Work** об'єднує всі репозиторії над **одним** `CatalogDbContext` (Scoped). Репозиторії лише змінюють стан у контексті, а `SaveChangesAsync()` викликається **один раз** наприкінці бізнес-операції, тож EF Core зберігає все в одній транзакції. `DbUpdateConcurrencyException` і порушення UNIQUE / FK / CHECK перетворюються на `ConflictException` (409).

**Specification pattern** (`Ardalis.Specification`, папка `Bll/Specifications`):
- `HotelsFilterSpec`: пошук, місто, мін. зірковість, мін. рейтинг, публікація; сортування `name|stars|rating|city|created` × `asc|desc`; `Skip/Take`;
- `RoomTypesFilterSpec` — **друга специфікація з іншими критеріями** (ціна, місткість, `amenity` через `RoomTypeAmenities.Any(...)`, `Include(Hotel)`). Вона працює через **той самий** `GenericRepository.ListAsync(spec)` → `WithSpecification()` без змін у репозиторії.
- `totalCount` рахує `CountAsync(spec)`, тобто ті самі критерії без сортування й пагінації (`SELECT COUNT(*)`).

**Пагінація, фільтрація, сортування виконуються в SQL:** `WHERE … ORDER BY … OFFSET @p ROWS FETCH NEXT @n ROWS ONLY` до `ToListAsync()`. Повні таблиці в пам'ять не завантажуються.

- Контракт запиту: `page` (з 1), `pageSize` (20 за замовчуванням, максимум 100), фільтри, `sortBy`, `sortDir`.
- Контракт відповіді: `items`, `totalCount`, `page`, `pageSize`, `totalPages`, `hasNext`, `hasPrevious`.
- Ті самі метадані дублюються в заголовках `X-Total-Count`, `X-Page`, `X-Page-Size`, `X-Total-Pages`.

## 6. BLL, валідація, обробка помилок, логування

**Сервіси:** `IHotelService`, `IRoomTypeService`, `IAmenityService`.
- Правила самої сутності (ціна > 0, дубль назви, повторна деактивація) перевіряє **сутність** і кидає `DomainException`.
- Правила, що потребують інших даних з БД (унікальність slug, номер кімнати в межах готелю, існування готелю чи зручності), перевіряє **сервіс**.

**Валідація без дублювання правил:**
- **DataAnnotations** на DTO для простих правил (`Required`, `StringLength`, `Range`). `[ApiController]` відхиляє такий запит до виклику дії.
- **FluentValidation** (`Bll/Validators`) для складних правил: формат slug, ціна > 0 з точністю 2 знаки, допустимі `BedType` і поля сортування, координати разом, `MaxPrice ≥ MinPrice`, правило доплати.
- Валідатори зареєстровано через `AddValidatorsFromAssemblyContaining` і **викликано явно** в контролерах. Застарілий `FluentValidation.AspNetCore` не використовується.
- Обидва рівні повертають **400 `ValidationProblemDetails`** з переліком помилок по полях.

**ProblemDetails:** один глобальний `CatalogExceptionHandler` (`IExceptionHandler` + `AddProblemDetails`).

| Виняток | HTTP |
|---|---|
| `EntityNotFoundException` | 404 |
| `ValidationException` | 400 |
| `ConflictException`, `DomainException` | 409 |
| інше | 500 |

Технічні деталі видно лише в Development. Кожен виняток логується **один раз** — в обробнику. Вбудований запис `ExceptionHandlerMiddleware` вимкнено в `Serilog:MinimumLevel:Override`, щоб уникнути дубля.

**Serilog** (`Serilog.AspNetCore`):
- структуровані властивості `CorrelationId` (заголовок `X-Correlation-ID`), `RequestPath`, `UserId`, `Service`;
- sinks: **console** і **file** (`logs/catalog-*.log`, JSON-властивості);
- рівні задаються в `appsettings.json` → `Serilog:MinimumLevel`;
- SQL-команди EF Core (`Microsoft.EntityFrameworkCore.Database.Command`) пишуться на рівні `Information`, тому в лозі видно, що eager виконує 1 запит, а explicit — 2.

## 7. API й приклади запитів

| Метод і шлях | Опис | Статуси |
|---|---|---|
| `GET /api/hotels?page=&pageSize=&search=&city=&minStars=&minRating=&publishedOnly=&sortBy=&sortDir=` | список (специфікація 1) | 200, 400 |
| `GET /api/hotels/{id}` | картка готелю (**eager**) | 200, 404 |
| `POST /api/hotels` | створити | **201** + Location, 400, **409** (slug) |
| `PUT /api/hotels/{id}` | оновити | 200, 400, 404, 409 |
| `POST /api/hotels/{id}/publish` · `/unpublish` | публікація | **204**, 404 |
| `DELETE /api/hotels/{id}` | видалити (без типів номерів) | 204, 404, 409 |
| `GET /api/room-types?hotelId=&city=&minPrice=&maxPrice=&guests=&amenity=&sortBy=&sortDir=&page=&pageSize=` | пошук (специфікація 2) | 200, 400 |
| `GET /api/room-types/{id}` | тип номера зі зручностями (**explicit**) | 200, 404 |
| `POST /api/hotels/{hotelId}/room-types` | додати тип номера | 201, 400, 404, 409 |
| `PUT /api/room-types/{id}/price` | **змінити ціну** | 200, 400, 404 |
| `POST /api/room-types/{id}/amenities` · `DELETE …/amenities/{amenityId}` | M:N | 200 / 204, 400, 404, 409 |
| `POST /api/room-types/{id}/rooms` | додати номер | 201, 404, 409 |
| `POST /api/room-types/{id}/rooms/{roomId}/deactivate` · `/activate` | стан номера | 204, 404, 409 |
| `GET /api/amenities` · `/usage` · `/{code}/recent-room-types?since=` | довідник, LINQ M:N | 200, 404 |

```bash
API=http://localhost:5090      # або URL catalog-api з Aspire Dashboard

# пагінація: totalCount = кількість УСІХ записів, а не на сторінці
curl -i "$API/api/hotels?page=2&pageSize=5"

# фільтрація й сортування
curl "$API/api/hotels?minStars=4&sortBy=rating&sortDir=desc"
curl "$API/api/room-types?city=Львів&maxPrice=3000&amenity=wifi&sortBy=price&sortDir=desc"

# створення -> 201 + Location; повторно той самий slug -> 409
curl -i -X POST "$API/api/hotels" -H "Content-Type: application/json" \
     -d '{"name":"Kyiv Loft","slug":"kyiv-loft","city":"Київ","address":"вул. Саксаганського, 5","starRating":4}'

# порожній Name -> 400 з помилками по полях (ValidationProblemDetails)
curl -i -X POST "$API/api/hotels" -H "Content-Type: application/json" \
     -d '{"name":"","slug":"Bad Slug","city":"Київ","address":"x","starRating":7}'

# неіснуючий Id -> 404 ProblemDetails
curl -i "$API/api/hotels/999999"

# бізнес-операція: зміна ціни (інваріант > 0 у сутності)
curl -i -X PUT "$API/api/room-types/2/price" -H "Content-Type: application/json" -d '{"newPrice":3100}'

# eager (1 SQL) і explicit (2 SQL) — дивіться SQL у лозі консолі / logs/catalog-*.log
curl "$API/api/hotels/1"
curl "$API/api/room-types/1"
```

## 8. Тести й самоперевірка

```powershell
dotnet test
```

| Набір | Що перевіряє |
|---|---|
| `DomainTests` | ціна > 0, дубль типу в готелі, правило доплати зручності, повторна деактивація, формат slug |
| `RepositoryAndSpecificationTests` | **ідемпотентний сідінг**; `page=2&pageSize=5` дає `totalCount = 12`; фільтр + сортування; **друга специфікація** через той самий репозиторій; eager-граф; explicit завантажує лише запитане; LINQ M:N з `AddedAt`; `AssertConfigurationIsValid` |
| `ServiceTests` | 409 на дубль slug; 404; зміна ціни одним `SaveChanges`; номер кімнати в готелі; дубль зручності |
| `ApiTests` | метадані пагінації в тілі й заголовках; **400** з помилками по полях (DataAnnotations і FluentValidation); **201 + Location → 200 → 409**; **404** ProblemDetails; недопустиме поле сортування; фільтр типів номерів за зручністю й ціною; Swagger |

| Перевірка з методички | Результат |
|---|---|
| eager — 1 SQL-запит, explicit — 2 | видно в лозі `Microsoft.EntityFrameworkCore.Database.Command` (`GET /api/hotels/1` і `GET /api/room-types/1`) |
| POST з порожнім `Name` | 400 + `errors.Name` |
| повторне створення з тим самим slug | 409 ProblemDetails |
| неіснуючий Id | 404 ProblemDetails |
| `page=2&pageSize=5` | `totalCount` = усі записи (12 після сідінгу) |
| повторний запуск застосунку | seed не дублюється (`Hotels.Any()`) |
| друга специфікація | `RoomTypesFilterSpec` працює через той самий `ListAsync(spec)` |

## Знімки екрана

**Swagger: ендпоінти Catalog API**

![Swagger](docs/screenshots/lab-03/swagger.png)

**Пагінація: `GET /api/hotels?page=2&pageSize=5`.** `totalCount: 12` дорівнює кількості всіх записів; метадані є в тілі й у заголовках `x-total-count`, `x-page`, `x-page-size`, `x-total-pages`.

![Pagination](docs/screenshots/lab-03/pagination.png)

**400 `ValidationProblemDetails`: помилки по полях (`Name`, `StarRating`), тип `application/problem+json`**

![Validation 400](docs/screenshots/lab-03/validation-400.png)

**Лог SQL (Serilog + `Microsoft.EntityFrameworkCore.Database.Command`).** `GET /api/hotels/1` (eager) виконує один запит із JOIN, кінець якого видно вгорі. `GET /api/room-types/1` (explicit) виконує **два** запити: спочатку тип номера, потім `RoomTypeAmenities` зі зручностями.

![SQL log](docs/screenshots/lab-03/sql-log-eager-explicit.png)
