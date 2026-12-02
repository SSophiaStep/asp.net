# StayHub — система бронювання готелів (мікросервіси на .NET)

## Лабораторні роботи в репозиторії

| № | Тема | Гілка | Документація |
|---|---|---|---|
| 01 | Проєктування баз даних для мікросервісної архітектури (3 БД: Booking, Catalog, Reviews) | `lab-01` | [docs/lab-01/README.md](docs/lab-01/README.md) |
| 02 | Booking API: тришарова архітектура на ADO.NET та Dapper + .NET Aspire | `lab-02` | [docs/lab-02/README.md](docs/lab-02/README.md) |
| 03 | Catalog API: тришарова архітектура на EF Core (Code-First) | `lab-03` | [docs/lab-03/README.md](docs/lab-03/README.md) |
| 04 | Reviews API: Clean Architecture + CQRS (MediatR) + MongoDB | `lab-04` | [docs/lab-04/README.md](docs/lab-04/README.md) |
| 05 | **Мікросервісна платформа: .NET Aspire, YARP Gateway, Aggregator, OpenTelemetry, Serilog** | `lab-05` | цей файл (нижче) |

> З Лаб. 05 сервіси лежать у `src/Services/…`. Шляхи в документації Лаб. 02–04 відповідають стану їхніх гілок.

---

# Лаб. 05 — Платформа StayHub на .NET Aspire

**Практичне заняття № 05.** Побудова мікросервісної платформи з використанням .NET Aspire, OpenTelemetry для трасування та Serilog для структурованого логування.

Три мікросервіси з Лаб. 02–04 інтегровані в одну платформу:
- **AppHost** запускає все однією командою;
- **ServiceDefaults** дає однакові логування, трасування, health checks і service discovery;
- **API Gateway на YARP** — єдина точка входу на порту 5000;
- **Aggregator** паралельно опитує сервіси й повертає часткову відповідь, якщо якийсь із них недоступний;
- **CorrelationId** проходить через увесь ланцюжок викликів.

## Зміст

1. [Архітектура й структура рішення](#1-архітектура-й-структура-рішення)
2. [Як запустити](#2-як-запустити)
3. [AppHost](#3-apphost)
4. [ServiceDefaults: Serilog, OpenTelemetry, CorrelationId](#4-servicedefaults-serilog-opentelemetry-correlationid)
5. [Інтеграція сервісів Лаб. 02–04](#5-інтеграція-сервісів-лаб-0204)
6. [API Gateway (YARP)](#6-api-gateway-yarp)
7. [Aggregator](#7-aggregator)
8. [Перевірка в Aspire Dashboard](#8-перевірка-в-aspire-dashboard)
9. [Тести й самоперевірка](#9-тести-й-самоперевірка)

---

## 1. Архітектура й структура рішення

```mermaid
flowchart LR
    C[Клієнт] -->|:5000| GW[gateway<br/>YARP + CorrelationId]
    GW --> AG[aggregator]
    GW --> B[bookings-api<br/>Лаб. 02]
    GW --> CA[catalog-api<br/>Лаб. 03]
    GW --> R[reviews-api<br/>Лаб. 04]
    AG -->|Task.WhenAll| B
    AG -->|Task.WhenAll| CA
    AG -->|Task.WhenAll| R
    B --> SQL1[(SQL Server<br/>StayHub_Booking)]
    CA --> SQL2[(SQL Server<br/>StayHub_CatalogEf)]
    R --> M[(MongoDB<br/>StayHub_Reviews)]
```

| Компонент | Проєкт | Призначення |
|---|---|---|
| AppHost | `src/StayHub.AppHost` | Оркестрація: контейнери SQL Server і MongoDB, сервіси, Aggregator, Gateway, порядок старту. Бізнес-логіки немає. |
| ServiceDefaults | `src/StayHub.ServiceDefaults` | Serilog, OpenTelemetry (traces, metrics, logs), health checks, service discovery, resilience, CorrelationId. |
| ApiGateway | `src/StayHub.ApiGateway` | YARP: маршрути за логічними іменами сервісів; генерує CorrelationId; логує маршрутизацію та помилки; має власні метрики. |
| Aggregator | `src/StayHub.Aggregator` | Aggregator Pattern: картка бронювання й огляд готелю з трьох сервісів. |
| bookings-api | `src/Services/Bookings/*` | Лаб. 02: бронювання, ADO.NET + Dapper, SQL Server. |
| catalog-api | `src/Services/Catalog/*` | Лаб. 03: каталог готелів, EF Core, SQL Server. |
| reviews-api | `src/Services/Reviews/*` | Лаб. 04: відгуки, Clean Architecture, MongoDB. |

Залежності між проєктами односпрямовані:
- AppHost посилається на всі сервіси, Gateway і Aggregator.
- Сервіси, Gateway і Aggregator посилаються лише на ServiceDefaults.
- Сервіси нічого не знають про AppHost і один про одного.

## 2. Як запустити

Перед запуском має працювати **Docker Desktop**.

```powershell
dotnet run --project src/StayHub.AppHost
```

Dashboard відкривається автоматично. Після запуску:
- ресурси `sql`, `mongo`, `bookings-api`, `catalog-api`, `reviews-api`, `aggregator`, `gateway` мають статус **Running**;
- Gateway доступний на http://localhost:5000, список його маршрутів — на `GET /`.

**Пароль SQL Server** — це параметр-секрет `sql-password` у user secrets AppHost. Якщо AppHost уже запускався раніше, пароль там збережений. Якщо ні, Dashboard попросить ввести його під час першого запуску, або задайте вручну:

```powershell
dotnet user-secrets set "Parameters:sql-password" "<пароль>" --project src/StayHub.AppHost
```

Пароль має збігатися з тим, з яким створено volume `stayhub-booking-sqldata`.

**End-to-end перевірка через Gateway:**

```powershell
curl.exe -i http://localhost:5000/api/bookings/1
curl.exe -i "http://localhost:5000/api/hotels?page=1&pageSize=5"
curl.exe -i http://localhost:5000/api/hotels/1/rating
curl.exe -i "http://localhost:5000/api/reviews?hotelId=1"
curl.exe -i http://localhost:5000/api/aggregator/bookings/1/full
curl.exe -i http://localhost:5000/api/aggregator/hotels/1/overview
```

Кожна відповідь містить заголовок `X-Correlation-Id`.

## 3. AppHost

`src/StayHub.AppHost/Program.cs`:

| Ресурс | Налаштування |
|---|---|
| `sql` | `AddSqlServer("sql", sqlPassword)` — пароль через `AddParameter(..., secret: true)`; `WithDataVolume`, `ContainerLifetime.Persistent` |
| `BookingDb`, `CatalogDb` | бази `StayHub_Booking`, `StayHub_CatalogEf` |
| `mongo` → `ReviewsDb` | `AddMongoDB("mongo").WithDataVolume()`, база `StayHub_Reviews` |
| `bookings-api`, `catalog-api`, `reviews-api` | `AddProject` + `WithReference(db)` + `WaitFor(db)` + `WithHttpHealthCheck("/health")` |
| `aggregator` | `WithReference` на три сервіси, `WaitFor` на три сервіси |
| `gateway` | порт **5000**, `WithReference` на сервіси й aggregator, `WaitFor(aggregator)` |

Порядок старту: **бази → сервіси → aggregator → gateway**.

Імена баз збігаються з іменами рядків підключення, які сервіси читали ще в Лаб. 02–04 (`GetConnectionString("BookingDb")` тощо). Aspire передає їх як `ConnectionStrings__BookingDb`. У `appsettings.json` сервісів лишилися резервні рядки для запуску без Aspire.

`UseExistingDatabase=true` — варіант з уже встановленими SQL Server і MongoDB; рядки підключення беруться з `appsettings.json` AppHost.

## 4. ServiceDefaults: Serilog, OpenTelemetry, CorrelationId

`builder.AddServiceDefaults()` (`src/StayHub.ServiceDefaults/Extensions.cs`) підключає таке.

**Serilog** — кожен запис є об'єктом з полями:
- enrichers: `ServiceName`, `Environment`, `MachineName`, `ThreadId`, `TraceId`, `SpanId` і `CorrelationId` (останній — через `LogContext`);
- рівні: `Debug` у Development, `Information` у Production; шумні категорії EF Core, HttpClient, Polly і YARP відфільтровано; перевизначення — у секції `Serilog` в `appsettings.json` сервісу;
- вивід у консоль через `CompactJsonFormatter` (вкладка **Console logs**);
- `writeToProviders: true` передає записи в провайдер OpenTelemetry, тому вони з'являються у вкладці **Structured logs** з пошуком за властивостями.

**OpenTelemetry**:
- traces: ASP.NET Core (вхідні запити), HttpClient (вихідні), **SqlClient** (Dapper / ADO.NET / EF Core), **MongoDB** (`MongoDB.Driver.Core.Extensions.DiagnosticSources`), YARP, власні spans (`ActivitySource` з іменем застосунку);
- metrics: ASP.NET Core, HttpClient, runtime, власні метрики Gateway;
- експорт по OTLP на адресу, яку передає Aspire (`OTEL_EXPORTER_OTLP_ENDPOINT`).

**CorrelationId** (`CorrelationId.cs`):
- `CorrelationIdMiddleware` бере `X-Correlation-Id` з запиту або генерує новий GUID;
- записує його в `Request.Headers`, щоб YARP і HttpClient передали його далі;
- додає в `LogContext` і scope;
- повертає в заголовку відповіді;
- логує межі запиту: `Request started` / `Request finished` зі статусом і тривалістю.

`CorrelationIdHandler` (`DelegatingHandler`) додає той самий CorrelationId у кожен вихідний HTTP-виклик.

CorrelationId — бізнес-ідентифікатор звернення: його створює застосунок, і його можна назвати підтримці. TraceId — технічний ідентифікатор, який OpenTelemetry генерує автоматично. Обидва є в кожному записі лога.

**Інше:**
- `/health` (усі перевірки, зокрема MongoDB у reviews-api) і `/alive` (перевірка `live`);
- service discovery і стандартний resilience handler для всіх `HttpClient`;
- окремий pipeline і circuit breaker на кожен сервіс (`SelectPipelineByAuthority`).

## 5. Інтеграція сервісів Лаб. 02–04

Зміни в сервісах мінімальні, бізнес-логіка не змінювалась:

| Що | Де |
|---|---|
| reference на ServiceDefaults | `*.Api.csproj` / `*.WebApi.csproj` |
| `builder.AddServiceDefaults()` + `app.MapDefaultEndpoints()`; прибрано власний `UseSerilog` і власний `CorrelationIdMiddleware` (тепер у ServiceDefaults) | `Program.cs` |
| `Microsoft.EntityFrameworkCore.Database.Command: Information` (SQL-команди для демо Лаб. 03) — тепер у конфігурації, а не в коді | `appsettings*.json` catalog-api |
| підписка драйвера MongoDB на трасування (`DiagnosticsActivityEventSubscriber`) | `MongoDbContext` reviews-api |
| `ActivitySource` для бізнес-операцій (лише spans, логіка без змін) | `Telemetry.cs` + сервіси BLL, `TracingBehavior` reviews-api |

**Власні spans бізнес-операцій** (`ActivitySource`, ServiceDefaults підписується на `StayHub.*`; теги — лише ідентифікатори й статуси, без персональних даних):
- bookings-api: `Booking.Create`, `Booking.ChangeStatus`, `Payment.Register`;
- catalog-api: `Hotel.Create`, `Hotel.Update`, `RoomType.ChangePrice`;
- reviews-api: `TracingBehavior` у конвеєрі MediatR — span `Command …` / `Query …` на кожен запит;
- aggregator: `AggregateBookingCard`, `AggregateHotelOverview`.

Бізнес-події сервіси вже логують структуровано, наприклад:
- `Booking {BookingId} status changed to {Status}`;
- `Payment {PaymentId} of {Amount} registered for booking {BookingId}`;
- `Room type {RoomTypeId} price changed {OldPrice} -> {NewPrice}`;
- `LoggingBehavior` у reviews-api.

`ServiceName` і `CorrelationId` до них додаються автоматично.

Префікси API: `/api/bookings`, `/api/guests`, `/api/rooms` (bookings-api); `/api/hotels`, `/api/room-types`, `/api/amenities` (catalog-api); `/api/reviews`, `/api/discussions`, `/api/hotels/{id}/rating` (reviews-api). Кожен сервіс має Swagger і повертає ProblemDetails.

## 6. API Gateway (YARP)

Маршрути й кластери описані в `src/StayHub.ApiGateway/appsettings.json`, секція `ReverseProxy`.

| Маршрут | Шаблон | Кластер | Order |
|---|---|---|---|
| `aggregator` | `/api/aggregator/{**catch-all}` | `http://aggregator` | 1 |
| `hotel-rating` | `/api/hotels/{hotelId}/rating` | `http://reviews-api` | 1 — специфічніший за `hotels` |
| `bookings`, `guests`, `rooms` | `/api/bookings/{**catch-all}`… | `http://bookings-api` | 10 |
| `hotels`, `room-types`, `amenities` | `/api/hotels/{**catch-all}`… | `http://catalog-api` (RoundRobin) | 10 |
| `reviews`, `discussions`, `events` | `/api/reviews/{**catch-all}`… | `http://reviews-api` | 10 |

- **Адреси** — логічні імена ресурсів. `AddServiceDiscoveryDestinationResolver()` замінює їх реальними адресами від Aspire.
- **Політики:** `ActivityTimeout` (30 с для сервісів, 15 с для aggregator), `MaxRequestBodySize` 1 МБ для маршрутів із записом, метадані `Team` і `Version`.
- **Конвеєр:** `MapDefaultEndpoints()` (CorrelationIdMiddleware — генерація на вході) → `GatewayLoggingMiddleware` → `MapReverseProxy()`. YARP копіює заголовки запиту, тож `X-Correlation-Id` доходить до сервісу.

**Логування Gateway:**
- вхідний запит: метод, шлях, IP клієнта;
- рішення про маршрут: `route → cluster → destination`;
- результат: статус, тривалість, розмір відповіді;
- помилки проксування з деталями (`IForwarderErrorFeature`: connection refused, timeout).

**Метрики Gateway** (`StayHub.ApiGateway`, вкладка Metrics):

| Метрика | Що показує |
|---|---|
| `stayhub.gateway.requests` | кількість запитів → RPS |
| `stayhub.gateway.request.duration` | тривалість → середній час відповіді |
| `stayhub.gateway.proxy.errors` | помилки проксування → частка помилок |

Теги: `route`, `cluster`, `status_code`.

## 7. Aggregator

| Ендпоінт | Що повертає |
|---|---|
| `GET /api/aggregator/bookings/{id}/full` | **Картка бронювання.** 1) бронювання з bookings-api (обов'язкове); 2) `HotelId` номерів з bookings-api (паралельно); 3) для кожного готелю **паралельно** (`Task.WhenAll`): опис з catalog-api, рейтинг і 3 свіжі відгуки з reviews-api. |
| `GET /api/aggregator/hotels/{id}/overview` | **Огляд готелю:** три одночасні виклики (catalog-api, рейтинг, відгуки). |

- **Typed HttpClients:** `BookingsClient`, `CatalogClient`, `ReviewsClient`.
  - `BaseAddress = "https+http://<ім'я-сервісу>"` — адресу підставляє service discovery.
  - CorrelationId і resilience додає ServiceDefaults.
  - Кожен виклик логується: `Calling catalog-api GET /api/hotels/1` → `catalog-api responded 200 in 12 ms`.
- **Часткові відмови:** недоступність catalog-api або reviews-api не дає помилки 500.
  - Відповідь 200 містить усі отримані дані, `warnings` і `sources` (`"reviews-api": "unavailable"`).
  - Якщо недоступний обов'язковий bookings-api — 503 ProblemDetails. Неіснуюче бронювання — 404.
- **Таймаути:** спрацьовують швидко (2 с на спробу).
  - Після кількох збоїв відкривається circuit breaker саме цього сервісу.
  - Наступні запити отримують часткову відповідь миттєво.
- **CancellationToken** клієнта передається в усі виклики. Скасування не маскується під «сервіс недоступний».
- **Узгодженість даних:**
  - у картці лише готелі, номери яких є в цьому бронюванні;
  - лише відгуки цього готелю;
  - якщо назва в каталозі відрізняється від знімка в бронюванні — попередження.
- **DTO:** описують бізнес-сценарій (`BookingCardDto`, `HotelCard`, `RatingSummary`, `ReviewSnippet`). JSON у camelCase, `null` не серіалізується.
- **Власні spans:** `AggregateBookingCard`, `AggregateHotelOverview` (теги `booking.id`, `aggregator.warnings`).

Приклад часткової відповіді (reviews-api зупинено):

```json
{
  "booking": { "id": 1, "bookingNumber": "BK-SEED-0001", "status": "Paid", "rooms": [ { "roomId": 101, "hotelId": 1, "hotelName": "Готель «Буковина»" } ] },
  "hotels": [ { "hotelId": 1, "name": "Готель «Буковина»", "city": "Чернівці", "stars": 4 } ],
  "warnings": [ "reviews-api is unavailable — related data is missing from the response" ],
  "sources": { "bookings-api": "ok", "catalog-api": "ok", "reviews-api": "unavailable" }
}
```

## 8. Перевірка в Aspire Dashboard

1. **Resources:** усі ресурси в статусі Running, у сервісів health `Healthy`.
2. **Traces:** виконайте `GET http://localhost:5000/api/aggregator/bookings/1/full` і відкрийте trace `gateway: GET /api/aggregator/{**catch-all}`. Ієрархія spans:
   - `gateway → aggregator (AggregateBookingCard)`;
   - `→ bookings-api` (spans SQL `StayHub_Booking`);
   - `→ catalog-api` (SQL `StayHub_CatalogEf`) і `reviews-api` (MongoDB `aggregate`) — **одночасно**, а не одне за одним.
3. **Structured logs:** візьміть `X-Correlation-Id` з відповіді, відфільтруйте за `CorrelationId = <значення>`. Мають знайтися записи gateway, aggregator, bookings-api, catalog-api і reviews-api. У деталях запису є `ServiceName`, `Environment`, `MachineName`, `TraceId`, `SpanId`.
4. **Часткова відмова:**
   - зупиніть `reviews-api` кнопкою Stop у Dashboard і повторіть запит до aggregator: буде 200 з `warnings`, у Structured logs — warning `reviews-api is unavailable`;
   - запустіть `reviews-api` знову: відповідь знову повна.
5. **Gateway проти прямого виклику:** порівняйте `http://localhost:5000/api/hotels/1` і пряму адресу `catalog-api` з Dashboard. Через Gateway з'являються записи маршрутизації та метрики `stayhub.gateway.*`. CorrelationId генерується в обох випадках (ServiceDefaults), але через Gateway той самий id проходить увесь ланцюжок.

**Скріншоти** (`docs/screenshots/lab-05/`):

![Ресурси Running](docs/screenshots/lab-05/resources.png)

![Trace агрегувального запиту](docs/screenshots/lab-05/trace-aggregator.png)

![Логи за CorrelationId](docs/screenshots/lab-05/logs-correlation.png)

![reviews-api зупинено](docs/screenshots/lab-05/reviews-stopped.png)

![Часткова відповідь](docs/screenshots/lab-05/partial-response.png)

## 9. Тести й самоперевірка

```powershell
dotnet test
```

`tests/StayHub.Platform.Tests`, 21 тест:

| Група | Що перевіряє |
|---|---|
| `AggregationServiceTests` | повна картка; reviews-api або catalog-api недоступні → часткова відповідь з одним попередженням; **паралельність** (бар'єр, який проходять лише одночасні виклики); узгодженість назви готелю; 404 / 503; скасування клієнтом не маскується |
| `AggregatorApiTests` | service discovery за `services:*`; CorrelationId доходить до кожного сервісу; camelCase без null; 200 з warnings замість 500; ProblemDetails 404 / 503; `/health`, `/alive` |
| `GatewayTests` | реальне проксування YARP на тестовий сервер; генерація й збереження CorrelationId; 502 при недоступному сервісі; пріоритет маршрутів (`Order`) |
| `CorrelationIdTests` | `CorrelationIdHandler` передає id у вихідні виклики |

Тести Лаб. 02–04 після інтеграції проходять без змін.

**Самоперевірка:**
- [x] структура Aspire solution: AppHost, ServiceDefaults, Gateway, Aggregator, `src/Services/*` (3 сервіси)
- [x] AppHost запускає SQL Server і MongoDB (volume, секретний пароль), `WaitFor`, `WithReference`
- [x] Serilog: однакові JSON-логи; `ServiceName`, `CorrelationId`, `Environment`, `MachineName`, `TraceId`, `SpanId`
- [x] OpenTelemetry: вхідні й вихідні HTTP, SQL, MongoDB, власні spans; логи й метрики в Dashboard
- [x] YARP + service discovery, catch-all маршрути, `Order`, таймаути, метадані, обмеження тіла
- [x] CorrelationId генерується в Gateway і передається через усі сервіси
- [x] сервіси Лаб. 02–04 змінено мінімально: `Program.cs`, reference, конфігурація
- [x] Aggregator: `Task.WhenAll`, typed clients, часткові відмови, CancellationToken
- [x] Gateway логує маршрут, тривалість, розмір, помилки; метрики RPS, часу й помилок
