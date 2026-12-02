# StayHub.Bookings — мікросервіс «Бронювання»

**Практичне заняття № 02.** ASP.NET. Тришарова архітектура на базі ADO.NET та Dapper.

> **Гілка:** `lab-02`. Це вертикальний зріз (Vertical Slice) на базі Проєкту №1 з Лаб. 01 (`StayHub_Booking`). Шари: **DAL** (ADO.NET + Dapper, Generic Repository, Unit of Work) → **BLL** (сервіси, DTO, AutoMapper, доменні винятки) → **Web/API** (контролери, ProblemDetails, Swagger). Запуск через **.NET Aspire**.

## Лабораторні роботи в репозиторії

| № | Тема | Гілка | Документація |
|---|---|---|---|
| 01 | Проєктування баз даних для мікросервісної архітектури (3 БД: Booking, Catalog, Reviews) | `lab-01` | [docs/lab-01/README.md](docs/lab-01/README.md) |
| 02 | Тришарова архітектура на ADO.NET та Dapper + .NET Aspire | `lab-02` | цей файл (нижче) |

## Зміст

1. [Що потрібно для запуску](#1-що-потрібно-для-запуску)
2. [Запуск через Aspire (одна команда)](#2-запуск-через-aspire-одна-команда)
3. [Схема рішення](#3-схема-рішення)
4. [DAL: репозиторії й Unit of Work](#4-dal-репозиторії-й-unit-of-work)
5. [BLL: сервіси, DTO, валідація](#5-bll-сервіси-dto-валідація)
6. [Web/API: ендпоінти й статуси](#6-webapi-ендпоінти-й-статуси)
7. [Приклади запитів (curl)](#7-приклади-запитів-curl)
8. [Тести](#8-тести)
9. [Самоперевірка за методичкою](#9-самоперевірка-за-методичкою)
10. [Git](#10-git)

---

## 1. Що потрібно для запуску

- .NET SDK 8.0 або новіший (`dotnet --list-sdks`);
- Docker Desktop (запущений): Aspire піднімає в ньому SQL Server;
- (необов'язково) Visual Studio 2022 17.10+ / Rider / VS Code з C# Dev Kit.

Окремо встановлювати workload Aspire не потрібно. AppHost використовує NuGet-SDK `Aspire.AppHost.Sdk`, і він завантажується автоматично під час `dotnet build`.

## 2. Запуск через Aspire (одна команда)

```powershell
git clone https://github.com/SSophiaStep/asp.net.git
cd asp.net
git checkout lab-02

dotnet run --project src/StayHub.Bookings.AppHost
```

Що відбувається:

1. Aspire запускає контейнер **SQL Server 2022** (ресурс `sql`, дані зберігаються у volume `stayhub-booking-sqldata`) і створює базу **`StayHub_Booking`** (ресурс `BookingDb`).
2. Коли база готова (`WaitFor`), стартує **`booking-api`**. Рядок підключення `ConnectionStrings__BookingDb` Aspire передає автоматично: ім'я ресурсу збігається з іменем рядка підключення в API.
3. API під час старту застосовує скрипти з Лаб. 01 (`db/00_create_database.sql → schema.sql → procedures.sql → seed.sql`). Вони ідемпотентні, тому повторний запуск безпечний.
4. У консолі з'явиться посилання на **Aspire Dashboard**. Там `sql`, `BookingDb` і `booking-api` мають статус **Running**. Відкрийте URL `booking-api` і додайте `/swagger`.

**Варіант 1: існуюча база з Лаб. 01** (наприклад, контейнер з `docker compose` лаби 1 на `localhost:1433`):

```powershell
dotnet run --project src/StayHub.Bookings.AppHost -- --UseExistingDatabase=true
```

Рядок підключення береться з `src/StayHub.Bookings.AppHost/appsettings.json` → `ConnectionStrings:BookingDb`.

**Без Aspire**, лише API проти існуючої бази:

```powershell
$env:ConnectionStrings__BookingDb = "Server=localhost,1433;Database=StayHub_Booking;User Id=sa;Password=StayHub_Dev_Passw0rd!;TrustServerCertificate=True"
dotnet run --project src/StayHub.Bookings.Api      # http://localhost:5080/swagger
```

Рядок підключення лежить в `appsettings.json` (`ConnectionStrings:BookingDb`) і перевизначається змінною оточення `ConnectionStrings__BookingDb`.

## 3. Схема рішення

```
StayHub.Bookings.sln
├── db/                              SQL-скрипти бази з Лаб. 01 (схема, 6 процедур, seed, тести)
├── src/
│   ├── StayHub.Bookings.Domain      моделі, константи статусів, коди помилок SQL, доменні винятки
│   ├── StayHub.Bookings.Dal         IGenericRepository, репозиторії (ADO.NET, Dapper), UnitOfWork,
│   │                                SqlExceptionTranslator, DatabaseInitializer
│   ├── StayHub.Bookings.Bll         сервіси + інтерфейси, DTO, профіль AutoMapper, реєстрація DI
│   ├── StayHub.Bookings.Api         контролери, DomainExceptionHandler (ProblemDetails), Serilog, Swagger
│   └── StayHub.Bookings.AppHost     .NET Aspire: SQL Server + API
└── tests/StayHub.Bookings.Tests     unit (BLL), API (WebApplicationFactory), integration (DAL/UoW)
```

```
 HTTP ─▶ Api (Controllers) ──▶ Bll (Services, DTO, AutoMapper) ──▶ Dal (UnitOfWork ─▶ Repositories) ─▶ SQL Server
              │                         │                                   │
              └──────────── Domain (моделі, доменні винятки) ◀──────────────┘
```

Залежності спрямовані в один бік: **Api → Bll → Dal**. Domain підключають і Dal, і Bll. Контролер звертається лише до сервісу і ніколи до репозиторію. **SQL є тільки в DAL.**

## 4. DAL: репозиторії й Unit of Work

| Інтерфейс | Реалізація | Технологія | Що демонструє |
|---|---|---|---|
| `IGenericRepository<T>` | `BaseDapperRepository<T>` | Dapper | спільний CRUD (`GetById`, `GetAll`, `Add`, `Delete`) написано один раз; м'яке видалення для таблиць з `IsDeleted` |
| `IGuestRepository` | `GuestRepository` | **чистий ADO.NET** | `SqlCommand`, типізовані `SqlParameter`, ручне читання `SqlDataReader`, `OUTPUT INSERTED`, оптимістична конкурентність (`RowVersion`), екранування `LIKE`. Свідомо **не** успадковує Generic Repository |
| `IBookingRepository : IGenericRepository<Booking>` | `BookingRepository` | Dapper | **multi-mapping** Booking + BookingDetails + BookingRooms одним запитом; пагінація `COUNT(*) OVER()`; виклики процедур `usp_Booking_Create`, `usp_Booking_ChangeStatus`, `usp_Booking_SoftDelete`; `UPDLOCK` |
| `IRoomRepository : IGenericRepository<Room>` | `RoomRepository` | Dapper | `WHERE Id IN @Ids`, пошук вільних номерів, `MERGE` (синхронізація копії Каталогу) |
| `IPaymentRepository : IGenericRepository<Payment>` | `PaymentRepository` | Dapper | вставка з `OUTPUT INSERTED.Id`, агрегація суми, пошук за ключем ідемпотентності |

**Захист від SQL-ін'єкцій.** Усі значення передаються **лише параметрами**, жодної конкатенації вхідних даних. Ім'я таблиці в `BaseDapperRepository<T>` — це константа з коду, а не вхідні дані.

**Unit of Work** (`UnitOfWork`, Scoped). Відкриває **одне** з'єднання на HTTP-запит. Усі репозиторії отримують це з'єднання і функцію доступу до **поточної** транзакції (`Func<SqlTransaction?>`). `BeginTransactionAsync` / `CommitAsync` / `RollbackAsync` гарантують, що виконується або все, або нічого. `DisposeAsync` повертає з'єднання в пул.

Якщо процедура з `XACT_ABORT ON` уже відкотила транзакцію на сервері, `RollbackAsync` це враховує (zombie-транзакція).

**Рівень ізоляції й таймаути:**

| Параметр | Значення | Чому |
|---|---|---|
| Ізоляція транзакцій UoW | `READ COMMITTED` | у БД увімкнено `READ_COMMITTED_SNAPSHOT` (Лаб. 01), тому читачі не блокують записувачів |
| Захист від гонок | точкові блокування `UPDLOCK` / `HOLDLOCK` (бронювання при оплаті, перевірка доступності номера в процедурі) | `SERIALIZABLE` для всієї транзакції дав би менше аномалій, але більше блокувань і ризик **deadlock**. Точкове блокування дає потрібну узгодженість лише там, де вона критична |
| `CommandTimeout` | 30 с | довгі блокування не «підвішують» HTTP-запит |

**Помилки БД → доменні винятки** (`SqlExceptionTranslator`). Сирі SQL-повідомлення в API не потрапляють.

| SQL | Виняток | HTTP |
|---|---|---|
| `THROW 50001/50006/50008` (не знайдено) | `NotFoundException` | 404 |
| `THROW 50003/50004/50009/50011/50012/50013` (недопустимий перехід, номер зайнятий, переплата…) | `BusinessConflictException` | 409 |
| `THROW 50005` (RowVersion) | `ConcurrencyException` | 409 |
| `THROW 50002/50007/50010/50014` | `ValidationException` | 400 |
| `2601`, `2627` (UNIQUE), `547` (FK/CHECK) | `BusinessConflictException` | 409 |

## 5. BLL: сервіси, DTO, валідація

| Сервіс | Операції |
|---|---|
| `IGuestService` | пошук з пагінацією, CRUD, оновлення з `RowVersion` |
| `IRoomService` | список, вільні номери на період, upsert копії з Каталогу, деактивація |
| `IBookingService` | список/деталі/історія, **створення (транзакція)**, підтвердження, скасування, заселення, виселення, м'яке видалення |
| `IPaymentService` | **оплата (транзакція)** з ідемпотентністю |

**Транзакційні бізнес-операції (≥ 2 репозиторії в одній транзакції):**

1. **`BookingService.CreateAsync`:** `Guests` (ADO.NET) знаходить або **створює** гостя, далі `Rooms` перевіряє номери, далі `Bookings.AddAsync` → `usp_Booking_Create` (**знімок** назви й ціни номера в `BookingRooms` за політикою дублювання Лаб. 01). Якщо номер зайнятий (`THROW 50009` у другому репозиторії), відкочується все, і новий гість **не** зберігається.
2. **`PaymentService.PayAsync`:** `Bookings.GetForUpdateAsync` (UPDLOCK), далі `Payments.AddAsync`, далі за повної оплати `Bookings.ChangeStatusAsync(Paid)`. Помилка на третьому кроці відкочує вставлений платіж.

**Валідація на двох рівнях:**

- **модельна** (API): атрибути DataAnnotations на DTO та `IValidatableObject` для перевірок між полями (дати, `GuestId` або `Guest`). Некоректний запит отримує 400 ще до виклику сервісу;
- **бізнесова** (BLL): правила, що потребують стану БД (гість існує, номер активний, місткість, допустимий перехід статусу, сума платежу ≤ боргу).

**Конкурентність і повтори (C.4):**

- **optimistic:** `RowVersion` повертається в DTO. Для `PUT /api/guests/{id}` його передають у тілі, для змін статусу бронювання — у заголовку `If-Match`. Якщо запис уже змінили, повертається 409;
- **pessimistic:** оплата блокує рядок бронювання (`UPDLOCK`), тож дві паралельні оплати не дадуть переплати;
- **idempotency:** заголовок `Idempotency-Key` для `POST /api/bookings/{id}/payments` зберігається як `ExternalTransactionId` (UNIQUE). Повторний запит повертає 200 з існуючим платежем і нічого не списує вдруге.

**AutoMapper:** профіль `BookingProfile` підключено централізовано (`AddBookingServices`), конфігурацію перевіряє тест `AssertConfigurationIsValid`. Ліцензійний ключ (AutoMapper 15+) задається в `AutoMapper:LicenseKey` або змінною `AutoMapper__LicenseKey`. Без нього застосунок працює, лише пише попередження в лог.

**Логування:** Serilog. Кожен запис має `CorrelationId` (заголовок `X-Correlation-ID` або згенерований). Паролі, email і рядки підключення в лог не потрапляють.

## 6. Web/API: ендпоінти й статуси

| Метод і шлях | Опис | Статуси |
|---|---|---|
| `GET /api/guests?search=&page=&pageSize=` | пошук гостей | 200, 400 |
| `GET /api/guests/{id}` | гість | 200, 404 |
| `POST /api/guests` | створити | **201** + Location, 400, 409 |
| `PUT /api/guests/{id}` | оновити (з `rowVersion`) | 200, 400, 404, 409 |
| `DELETE /api/guests/{id}` | м'яке видалення | **204**, 404 |
| `GET /api/rooms` | активні номери | 200 |
| `GET /api/rooms/{id}` | номер | 200, 404 |
| `GET /api/rooms/available?checkIn=&checkOut=&guests=` | вільні номери | 200, 400 |
| `POST /api/rooms` | upsert копії номера з Каталогу | 201 / 200, 400 |
| `DELETE /api/rooms/{id}` | деактивувати | 204, 404 |
| `GET /api/bookings?guestId=&status=&checkInFrom=&checkInTo=&page=&pageSize=` | список | 200, 400 |
| `GET /api/bookings/{id}` | бронювання + деталі + номери + оплачено | 200, **404** |
| `GET /api/bookings/{id}/history` | історія статусів | 200, 404 |
| `POST /api/bookings` | **створити (транзакція)** | **201** + Location, 400, 404, **409** |
| `POST /api/bookings/{id}/confirm` | Pending → Confirmed | **204**, 404, **409** |
| `POST /api/bookings/{id}/cancel` | → Cancelled (до оплати) | **204**, 404, 409 |
| `POST /api/bookings/{id}/check-in` | Paid → CheckedIn | **204**, 404, 409 |
| `POST /api/bookings/{id}/check-out` | CheckedIn → CheckedOut | **204**, 404, 409 |
| `DELETE /api/bookings/{id}` | м'яке видалення (Cancelled/CheckedOut) | 204, 404, 409 |
| `GET /api/bookings/{id}/payments` | платежі | 200, 404 |
| `POST /api/bookings/{id}/payments` | **оплатити (транзакція)**, заголовок `Idempotency-Key` | **201**, 200 (повтор), 400, 404, 409 |

- Атрибутна маршрутизація, `ActionResult<T>`, `201 + Location` через `CreatedAtAction`, `204 No Content` для дій без тіла (зміни статусу, DELETE).
- `CancellationToken` передається з контролера в BLL і DAL. Усі виклики БД асинхронні, `.Result` і `.Wait()` ніде не використовуються.
- Винятки перетворює на статуси **один** глобальний обробник `DomainExceptionHandler` (`IExceptionHandler` + `AddProblemDetails`). Відповідь має формат `application/problem+json` (RFC 9457) з полем `traceId`.
- Swagger UI відкривається за адресою **`/swagger`**, а корінь сайту `/` переадресовує туди.

## 7. Приклади запитів (curl)

Замініть `API` на URL `booking-api` з Aspire Dashboard (без Aspire: `http://localhost:5080`).

```bash
API=http://localhost:5080

# вільні номери на період
curl "$API/api/rooms/available?checkIn=2027-03-01&checkOut=2027-03-04&guests=2"

# створити бронювання для НОВОГО гостя (спецсимвол в імені — O'Brien)
curl -i -X POST "$API/api/bookings" -H "Content-Type: application/json" -d '{
  "guest": { "email": "sean.obrien@example.com", "fullName": "Sean O'\''Brien", "country": "IE" },
  "checkInDate": "2027-03-01", "checkOutDate": "2027-03-04",
  "roomIds": [302], "adultsCount": 2 }'
# -> 201 Created, Location: /api/bookings/6

# підтвердити й оплатити (повторіть оплату з тим самим ключем — 200, без другого списання)
curl -i -X POST "$API/api/bookings/6/confirm"
curl -i -X POST "$API/api/bookings/6/payments" -H "Content-Type: application/json" \
     -H "Idempotency-Key: pay-6-001" -d '{ "amount": 7800, "method": "Card" }'

# 409: повторне підтвердження вже оплаченого бронювання (ProblemDetails)
curl -i -X POST "$API/api/bookings/1/confirm"

# 409 + ВІДКАТ: новий гість + зайнятий номер 101 (BK-SEED-0001, 20–23.12.2026) — гостя не буде створено
curl -i -X POST "$API/api/bookings" -H "Content-Type: application/json" -d '{
  "guest": { "email": "rollback.demo@example.com", "fullName": "Rollback Demo" },
  "checkInDate": "2026-12-21", "checkOutDate": "2026-12-22", "roomIds": [101] }'
curl "$API/api/guests?search=rollback"          # -> порожньо: зміни першого репозиторію відкочено

# 404: неіснуючий Id (а не 500)
curl -i "$API/api/bookings/999999"

# 400: помилка валідації
curl -i -X POST "$API/api/bookings" -H "Content-Type: application/json" -d '{ "guestId": 1, "roomIds": [] }'
```

Те саме є у файлі [`src/StayHub.Bookings.Api/StayHub.Bookings.Api.http`](src/StayHub.Bookings.Api/StayHub.Bookings.Api.http) для VS / Rider / VS Code.

Приклад відповіді **409**:

```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.5.10",
  "title": "Business rule violation",
  "status": 409,
  "detail": "Invalid status transition: Paid -> Confirmed (booking 1)",
  "instance": "POST /api/bookings/1/confirm",
  "traceId": "0HN8..."
}
```

## 8. Тести

```powershell
dotnet test
```

| Набір | Що перевіряє |
|---|---|
| `MappingTests` | `AssertConfigurationIsValid`, мапінг знімка номерів і `RowVersion` у base64 |
| `BookingServiceTests` (unit, Moq) | **підтвердження неіснуючого бронювання → `NotFoundException`**; повторне підтвердження → `BusinessConflictException`; заселення неоплаченого; commit при успіху; **rollback гостя при помилці другого репозиторію**; невідомий номер; місткість; видалення активного бронювання |
| `PaymentServiceTests` (unit, Moq) | повна оплата → `Paid` в одній транзакції; часткова; переплата; **помилка другого репозиторію відкочує платіж**; ідемпотентний повтор; оплата `Pending` |
| `ApiTests` (WebApplicationFactory) | **404** і **409** у форматі `application/problem+json` з `traceId`; 400 до виклику сервісу; 201 + Location; доступність `swagger.json` |
| `DatabaseIntegrationTests` | проти справжньої БД: відкат першого репозиторію при помилці другого; зайнятий номер не створює гостя; `O'Brien'; DROP TABLE…` зберігається як текст |

Інтеграційні тести запускаються, лише якщо задано рядок підключення:

```powershell
$env:STAYHUB_TEST_DB = "Server=localhost,1433;Database=StayHub_Booking;User Id=sa;Password=StayHub_Dev_Passw0rd!;TrustServerCertificate=True"
dotnet test
```

## 9. Самоперевірка за методичкою

| Перевірка | Як | Очікуваний результат |
|---|---|---|
| Спецсимвол `O'Brien` | створити бронювання з `"fullName": "Sean O'Brien"` | 201, ім'я збережено без помилок SQL |
| Помилка в другому репозиторії відкочує перший | новий гість + зайнятий номер 101 (див. curl вище) | 409, гостя в `/api/guests?search=` немає |
| Підтвердити вже підтверджене | `POST /api/bookings/1/confirm` | **409** ProblemDetails |
| Неіснуючий Id | `GET /api/bookings/999999` | **404**, а не 500 |
| Aspire | `dotnet run --project src/StayHub.Bookings.AppHost` | у Dashboard `sql`, `BookingDb`, `booking-api` мають статус Running |
| Swagger | `<url booking-api>/swagger` | усі ендпоінти з DTO і статусами |

**Знімки екрана:**

Aspire Dashboard — `sql`, `BookingDb`, `booking-api` у статусі Running:

![Aspire Dashboard](docs/screenshots/aspire-dashboard.png)

Swagger UI — перелік ендпоінтів:

![Swagger](docs/screenshots/swagger.png)

## 10. Git

- `Main` — стабільна гілка; `lab-02` — інтеграційна гілка лабораторної.
- Функціональність розроблялась у гілках `feature/lab-02-*` (dal, bll, api, aspire, tests). Вони злиті в `lab-02` merge-комітами (`--no-ff`), тому історія показує окремі завдання.
