# StayHub — система бронювання готелів (мікросервіси на .NET)

## Лабораторні роботи в репозиторії

| № | Тема | Гілка | Документація |
|---|---|---|---|
| 01 | Проєктування баз даних для мікросервісної архітектури (3 БД: Booking, Catalog, Reviews) | `lab-01` | [docs/lab-01/README.md](docs/lab-01/README.md) |
| 02 | Booking API: тришарова архітектура на ADO.NET та Dapper + .NET Aspire | `lab-02` | [docs/lab-02/README.md](docs/lab-02/README.md) |
| 03 | Catalog API: тришарова архітектура на EF Core (Code-First) | `lab-03` | [docs/lab-03/README.md](docs/lab-03/README.md) |
| 04 | **Reviews API: Clean Architecture + CQRS (MediatR) + MongoDB** | `lab-04` | цей файл (нижче) |

---

# Лаб. 04 — StayHub.Reviews: Clean Architecture, CQRS, MongoDB

**Практичне заняття № 04.** ASP.NET. Clean Architecture з MongoDB.

Мікросервіс **«Відгуки та обговорення»** працює з документною базою Проєкту №3 з Лаб. 01 (`StayHub_Reviews`). Структура документів і назви індексів ті самі, що й у скриптах `database/reviews/` Лаб. 01, тож API відкриває вже наповнену базу без міграцій.

Що в ньому є:
- чотири шари Clean Architecture з правилом залежностей «тільки всередину» (перевіряється тестами);
- багатий доменний шар: сутності з інваріантами, Value Objects (`Author`, `Rating`, `StayPeriod`, `MessagePreview`), доменні винятки;
- CQRS на MediatR: окремі Commands/Queries та їхні Handlers;
- Pipeline Behaviors: Logging → UnhandledException → **Validation** → Performance;
- FluentValidation, зокрема асинхронні правила з запитом до БД;
- MongoDB.Driver: явний `BsonClassMap`, власні серіалізатори, embedded-документи, Aggregation Pipeline;
- оптимістична конкурентність через поле `version` + ETag/If-Match (409 Conflict);
- offset- і cursor-пагінація, повнотекстовий пошук (`$text`);
- створення індексів і сідінг через `IHostedService`, health check, ProblemDetails, Serilog;
- MongoDB у .NET Aspire разом із сервісами Лаб. 02–03.

## Зміст

1. [Як запустити](#1-як-запустити)
2. [Шари й залежності](#2-шари-й-залежності)
3. [Domain](#3-domain)
4. [Application: CQRS і Pipeline Behaviors](#4-application-cqrs-і-pipeline-behaviors)
5. [Infrastructure: MongoDB](#5-infrastructure-mongodb)
6. [Web API й приклади запитів](#6-web-api-й-приклади-запитів)
7. [Тести й самоперевірка](#7-тести-й-самоперевірка)

---

## 1. Як запустити

**Варіант А — .NET Aspire (усе однією командою).** Потрібен запущений Docker Desktop.

```powershell
dotnet run --project src/StayHub.Bookings.AppHost
```

AppHost піднімає SQL Server і **MongoDB** (контейнери з volume), а також `booking-api`, `catalog-api` і `reviews-api`. `reviews-api` чекає на готовність бази (`WaitFor`), потім створює індекси й заливає тестові дані. Рядок підключення Aspire передає як `ConnectionStrings__ReviewsDb`, і він має пріоритет над секцією `MongoDb`.

**Варіант Б — окремо, з локальною MongoDB.**

```powershell
docker run -d --name stayhub-mongo -p 27017:27017 mongo:7     # або встановлена MongoDB
dotnet run --project src/StayHub.Reviews.WebApi
```

Swagger: http://localhost:5100/swagger, health check: http://localhost:5100/health.

Якщо база вже наповнена скриптами Лаб. 01 (`database/reviews/*.js`), API її використає: сідінг перевіряє наявність даних і нічого не дублює.

Налаштування (`appsettings.json`, секція `MongoDb`):

| Ключ | Значення за замовчуванням | Призначення |
|---|---|---|
| `ConnectionString` | `mongodb://localhost:27017/?maxPoolSize=50&serverSelectionTimeoutMS=5000` | пул з'єднань і таймаут вибору сервера |
| `DatabaseName` | `StayHub_Reviews` | база Проєкту №3 |
| `InitializeOnStartup` | `true` | створювати індекси під час старту |
| `Seed` | `true` | заливати тестові дані (у `Production` сідінг вимкнено) |

Є файли `appsettings.Development.json`, `appsettings.Staging.json`, `appsettings.Production.json`.

## 2. Шари й залежності

```
src/
├── StayHub.Reviews.Domain          ← нічого не знає про інші шари (лише MongoDB.Bson для ObjectId)
├── StayHub.Reviews.Application     ← Domain;  MediatR, FluentValidation, AutoMapper
├── StayHub.Reviews.Infrastructure  ← Application, Domain;  MongoDB.Driver
└── StayHub.Reviews.WebApi          ← Application, Infrastructure (тільки для DI у Program.cs)
tests/
└── StayHub.Reviews.Tests
```

```mermaid
flowchart LR
    WebApi --> Application
    WebApi -. DI .-> Infrastructure
    Infrastructure --> Application
    Infrastructure --> Domain
    Application --> Domain
```

- **Domain** визначає інтерфейси репозиторіїв (`IReviewRepository`, `IDiscussionRepository`, `IMessageRepository`).
- **Application** визначає інтерфейси читання (`IReviewQueries`, `IDiscussionQueries`): запити повертають DTO одразу з проєкції БД.
- **Infrastructure** реалізує ці інтерфейси на MongoDB.Driver.
- **WebApi** знає лише `ISender` (MediatR). Контролери не звертаються ні до репозиторіїв, ні до MongoDB.

Тести `Domain_project_has_no_references_to_other_layers` і `Application_does_not_reference_Infrastructure_or_MongoDB_Driver` перевіряють, що правило залежностей не порушене.

## 3. Domain

| Тип | Що містить |
|---|---|
| `BaseEntity` | `Id` (ObjectId), `CreatedAt`, `UpdatedAt`, `Version` для оптимістичної конкурентності |
| `Review` (агрегат) | готель, бронювання, `StayPeriod`, `Author`, `Rating`, текст, тип поїздки, підоцінки, фото, **вбудовані коментарі**, статус `pending/published/hidden`, лічильник «корисно» |
| `Discussion` (агрегат) | тема, автор, теги, статус `open/closed`, лічильник повідомлень і **прев'ю 3 останніх повідомлень** (Extended Reference) |
| `Message` | окрема колекція, бо повідомлень може бути необмежено багато (Referencing) |
| Value Objects | `Author(GuestId, DisplayName, Country)`, `Rating(1..5)`, `StayPeriod(CheckIn, CheckOut, Nights)`, `MessagePreview` — рівність за значенням |
| Винятки | `DomainException` → 400, `NotFoundException` → 404, `ConflictException` → 409 |

Інваріанти живуть усередині сутностей, тож БД для їхньої перевірки не потрібна:
- `new Rating(10)` → `DomainException`;
- відгук із `bookingId` має містити період проживання;
- до прихованого відгуку не можна додати коментар;
- у закрите обговорення не можна написати повідомлення;
- підоцінки мають бути в межах 1..5;
- теги нормалізуються.

Колекції змінюються тільки через методи (`AddComment`, `RegisterMessage`…), а назовні віддаються як `IReadOnlyCollection`.

## 4. Application: CQRS і Pipeline Behaviors

| Commands (зміна стану) | Queries (читання) |
|---|---|
| `CreateReview`, `UpdateReview`, `DeleteReview` | `GetReviewById`, `GetReviewsList` (offset), `GetReviewsFeed` (cursor) |
| `AddComment`, `RemoveComment`, `ModerateReview`, `MarkReviewHelpful` | `GetHotelRating` (агрегація) |
| `CreateDiscussion`, `PostMessage`, `SetDiscussionStatus` | `GetDiscussionById`, `GetDiscussionsList`, `GetDiscussionMessages` |
| `RenameHotelInReviews` (подія з Catalog) | |

Кожен запит проходить такий конвеєр:

```
Request → LoggingBehavior → UnhandledExceptionBehavior → ValidationBehavior → PerformanceBehavior → Handler
```

- **ValidationBehavior** запускає всі валідатори запиту. Якщо є помилки, кидає `ValidationException` і **обробник не викликається**. У лог пишеться `handler NOT executed`, а клієнт отримує 400 зі списком усіх полів.
- **Асинхронні правила** `CreateReviewValidator` звертаються до БД: «гість уже залишав відгук на цей готель» і «на це бронювання відгук уже є».
- **PerformanceBehavior** пише попередження, якщо запит виконувався довше за 500 мс.
- **LoggingBehavior** логує назву запиту і час виконання.
- **AutoMapper** перетворює сутності на DTO: `ObjectId` → рядок, `Rating` → число, enum → camelCase.

Для сумісності з Лаб. 01 enum зберігаються в БД як camelCase-рядки (`hotelReply`).

## 5. Infrastructure: MongoDB

**Мапінг (`MongoMappings`).**
- Конвенції: camelCase, `IgnoreExtraElements`, `IgnoreIfNull`. Вони застосовуються лише до типів `StayHub.Reviews.*`.
- Явний `BsonClassMap` для сутностей. Приватні поля `_comments`, `_photos`, `_subRatings`, `_tags`, `_lastMessages` мапляться на `comments`, `photos`…
- Value Objects створюються через `MapCreator`.
- Власні серіалізатори: `RatingSerializer` (VO ↔ int) і `CamelCaseEnumSerializer<T>`.

**Документ `reviews`** (структура з Лаб. 01):

```json
{
  "_id": ObjectId("..."), "hotelId": 1, "hotelName": "Готель «Буковина»", "bookingId": 5,
  "stay": { "checkIn": ISODate(...), "checkOut": ISODate(...), "nights": 4 },
  "author": { "guestId": 4, "displayName": "John Smith", "country": "GB" },
  "rating": 5, "subRatings": { "cleanliness": 5, "location": 5 },
  "title": "...", "text": "...", "language": "uk", "status": "published",
  "comments": [ { "commentId": ObjectId("..."), "author": "Готель", "kind": "hotelReply", "text": "...", "createdAt": ISODate(...) } ],
  "helpfulVotes": 0, "schemaVersion": 2, "createdAt": ISODate(...), "version": 0
}
```

**Репозиторії.** `UpdateAsync` використовує `ReplaceOneAsync` з фільтром `{_id, version: expected}` і записує `version + 1`. Якщо документ не знайдено, окремо перевіряється, чи він узагалі існує: відсутній документ дає `NotFoundException` (404), інша версія — `ConflictException` (409). Документи з Лаб. 01 без поля `version` вважаються версією 0.

**Запити (`ReviewQueries`) — Aggregation Pipeline:**
- список: `$match` → `$facet { total: $count, items: $sort/$skip/$limit/$project }`. Кількість і сторінка беруться за один запит, а кількість коментарів рахується в БД через `$size`;
- стрічка: cursor-пагінація `_id < after` з `limit + 1`, тож продуктивність не падає на далеких сторінках;
- рейтинг готелю: `$group` (середнє, кількість, розподіл зірок) і підоцінки через `$objectToArray` → `$unwind` → `$group`;
- пошук: `$text` за текстовим індексом.

**Індекси (`IndexCreationService`, IHostedService).** Імена збігаються зі скриптом Лаб. 01, тому повторне створення нічого не ламає:

| Індекс | Поля | Призначення |
|---|---|---|
| `ix_reviews_hotel_status_created` | hotelId, status, createdAt↓ | список відгуків готелю (ESR) |
| `ix_reviews_hotel_rating` | hotelId, rating | агрегація рейтингу |
| `ix_reviews_author` | author.guestId | відгуки гостя |
| `ux_reviews_hotel_author` | hotelId, author.guestId — **unique** | один відгук від гостя на готель |
| `ux_reviews_booking` | bookingId — **unique partial** | один відгук на бронювання |
| `tx_reviews_text` | title, text — text | повнотекстовий пошук |
| `ix_reviews_photos` | photos — sparse | відгуки з фото |
| `ix_discussions_hotel_activity`, `ix_discussions_tags`, `ix_messages_discussion_id` | — | обговорення |

**Сідінг (`IDataSeeder` + `DataSeedingHostedService`).** Сідери запускаються за порядком `Order`. Кожен спершу перевіряє наявність даних, тому повторний запуск нічого не додає. У результаті в базі 23 відгуки на 12 готелів, 2 обговорення і 5 повідомлень.

**Health check** `mongodb` (команда `ping`) доступний на `/health`.

## 6. Web API й приклади запитів

| Метод | Маршрут | Опис |
|---|---|---|
| GET | `/api/reviews?hotelId=&status=&minRating=&search=&withPhotos=&sortBy=&page=&pageSize=` | список із фільтрами (offset) |
| GET | `/api/reviews/feed?hotelId=&after=&pageSize=` | стрічка (cursor) |
| GET | `/api/reviews/{id}` | відгук + заголовок `ETag: "version"` |
| POST | `/api/reviews` | створити → 201 + `Location`, тіло `{ "id": "..." }` |
| PUT | `/api/reviews/{id}` + `If-Match` | редагувати (409 при застарілій версії) |
| DELETE | `/api/reviews/{id}` + `If-Match` | видалити |
| POST / DELETE | `/api/reviews/{id}/comments[/{commentId}]` | коментарі (embedded) |
| POST | `/api/reviews/{id}/publish`, `/hide`, `/helpful` | модерація, «корисно» |
| GET | `/api/hotels/{hotelId}/rating` | рейтинг готелю (агрегація) |
| GET / POST | `/api/discussions`, `/api/discussions/{id}` | обговорення |
| GET / POST | `/api/discussions/{id}/messages` | повідомлення |
| POST | `/api/discussions/{id}/close`, `/reopen` | статус обговорення |
| POST | `/api/events/hotel-renamed` | подія від Catalog: оновити `hotelName` у відгуках |

Помилки повертаються як `application/problem+json` з `traceId`:

| Ситуація | Код |
|---|---|
| помилка валідації | 400 + `errors` за полями |
| `DomainException` | 400 |
| не знайдено | 404 |
| конфлікт версій або дубль ключа | 409 |
| MongoDB недоступна | 503 |

```powershell
$api = "http://localhost:5100"

# створення → 201, Location, { id }
$r = Invoke-RestMethod "$api/api/reviews" -Method Post -ContentType "application/json" -Body (@{
  hotelId = 3; hotelName = "Kyiv Grand Hotel"; guestId = 900; authorName = "Тест"; rating = 5; text = "Все чудово" } | ConvertTo-Json)
$id = $r.id

# rating = 10 → 400, обробник не виконується (у логах: handler NOT executed)
Invoke-WebRequest "$api/api/reviews" -Method Post -ContentType "application/json" -SkipHttpErrorCheck -Body (@{
  hotelId = 3; hotelName = "Kyiv Grand Hotel"; guestId = 901; authorName = "Тест"; rating = 10; text = "x" } | ConvertTo-Json)

# оптимістична конкурентність: перше оновлення з If-Match "0" → 200, друге з тим самим "0" → 409
$body = @{ rating = 4; text = "Оновлено" } | ConvertTo-Json
Invoke-WebRequest "$api/api/reviews/$id" -Method Put -ContentType "application/json" -Headers @{ "If-Match" = '"0"' } -Body $body
Invoke-WebRequest "$api/api/reviews/$id" -Method Put -ContentType "application/json" -Headers @{ "If-Match" = '"0"' } -Body $body -SkipHttpErrorCheck

# пошук, рейтинг, стрічка
Invoke-RestMethod "$api/api/reviews?search=сніданок"
Invoke-RestMethod "$api/api/hotels/1/rating"
Invoke-RestMethod "$api/api/reviews/feed?pageSize=5"
```

Перевірка в `mongosh`:

```js
use StayHub_Reviews
db.reviews.getIndexes()
db.reviews.findOne({ hotelId: 1 })
```

## 7. Тести й самоперевірка

```powershell
dotnet test tests/StayHub.Reviews.Tests

# + інтеграційні тести з реальною MongoDB (кожен тест створює й видаляє тимчасову базу)
$env:STAYHUB_TEST_MONGO = "mongodb://localhost:27017"; dotnet test tests/StayHub.Reviews.Tests
```

| Група | Що перевіряє |
|---|---|
| `DomainTests` | `Rating = 10` → `DomainException` без БД; рівність VO; інваріанти; прев'ю 3 повідомлень; версія |
| `ApplicationTests` | ValidationBehavior зупиняє невалідну команду до обробника; збираються всі помилки; асинхронний валідатор дублів; конфлікт версій; AutoMapper; правило залежностей шарів |
| `ApiTests` | `WebApplicationFactory`: 201 + Location, 400 ProblemDetails, 404, 409 за `If-Match`, Swagger |
| `MongoIntegrationTests` | структура документа (camelCase, VO → int, enum → рядок); конкурентне оновлення → Conflict; унікальний індекс; ідемпотентний сідінг; `$facet`, рейтинг, курсор, `$text` |

**Самоперевірка:**
- [x] 4 проєкти Clean Architecture, Domain без зовнішніх залежностей
- [x] Value Objects і інваріанти в сутностях
- [x] CQRS: окремі команди й запити, MediatR
- [x] Pipeline Behaviors, валідація до обробника
- [x] FluentValidation, зокрема асинхронні правила
- [x] MongoDB.Driver, `BsonClassMap`, власні серіалізатори
- [x] Embedded (коментарі), Referencing (повідомлення), Extended Reference (прев'ю)
- [x] Aggregation Pipeline (`$facet`, `$group`, `$unwind`, `$size`, `$text`)
- [x] offset- і cursor-пагінація
- [x] оптимістична конкурентність, ETag / If-Match → 409
- [x] індекси й сідінг через IHostedService, ідемпотентно
- [x] ProblemDetails, Serilog, health check, конфіги для середовищ
- [x] MongoDB у .NET Aspire

**Скріншоти** (`docs/screenshots/lab-04/`):

![Swagger: POST → 201 + Location](docs/screenshots/lab-04/swagger.png)

![Документ у MongoDB Compass](docs/screenshots/lab-04/compass-document.png)

![Індекси](docs/screenshots/lab-04/indexes.png)

![rating = 10 → 400 ValidationProblemDetails](docs/screenshots/lab-04/validation-400.png)

![Лог: запит відхилено ValidationBehavior](docs/screenshots/lab-04/validation-log.png)

![PUT з If-Match "0" → 200, version 1](docs/screenshots/lab-04/update-200.png)

![Повторний PUT з If-Match "0" → 409 Conflict](docs/screenshots/lab-04/conflict-409.png)
