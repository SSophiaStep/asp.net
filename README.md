# StayHub — система бронювання готелів (мікросервіси на .NET)

## Лабораторні роботи в репозиторії

| № | Тема | Гілка | Документація |
|---|---|---|---|
| 01 | Проєктування баз даних для мікросервісної архітектури (3 БД: Booking, Catalog, Reviews) | `lab-01` | [docs/lab-01/README.md](docs/lab-01/README.md) |
| 02 | Booking API: тришарова архітектура на ADO.NET та Dapper + .NET Aspire | `lab-02` | [docs/lab-02/README.md](docs/lab-02/README.md) |
| 03 | Catalog API: тришарова архітектура на EF Core (Code-First) | `lab-03` | [docs/lab-03/README.md](docs/lab-03/README.md) |
| 04 | Reviews API: Clean Architecture + CQRS (MediatR) + MongoDB | `lab-04` | [docs/lab-04/README.md](docs/lab-04/README.md) |
| 05 | Мікросервісна платформа: .NET Aspire, YARP Gateway, Aggregator, OpenTelemetry, Serilog | `lab-05` | [docs/lab-05/README.md](docs/lab-05/README.md) |
| 06 | gRPC-виклики та дворівневе кешування (Memory + Redis) | `lab-06` | [docs/lab-06/README.md](docs/lab-06/README.md) |
| 07 | Резильєнтність (Polly), бізнес-метрики та Health Checks | `lab-07` | [docs/lab-07/README.md](docs/lab-07/README.md) |
| 08 | **Подієва мікросервісна архітектура з RabbitMQ** | `lab-08` | цей файл (нижче) |

> З Лаб. 05 сервіси лежать у `src/Services/…`. Шляхи в документації попередніх лаб відповідають стану їхніх гілок.

---




# Лаб. 08 — Подієва архітектура з RabbitMQ

**Практичне заняття № 08.** Асинхронна подієва мікросервісна архітектура з брокером повідомлень.

У Лаб. 01 для дубльованих полів визначено політику «оновлюється подіями з Каталогу». Тепер вона реалізована:
- **catalog-api** (власник даних) публікує інтеграційні події;
- **bookings-api** оновлює локальну копію довідника номерів `dbo.Rooms`, а знімки в оформлених бронюваннях `dbo.BookingRooms` не змінює;
- **reviews-api** оновлює денормалізовану назву `hotelName` в усіх відгуках і обговореннях готелю.

| Подія | Routing key | Хто публікує | Хто споживає | Що змінюється |
|---|---|---|---|---|
| `RoomTypePriceChangedEvent` | `room_type.price_changed` | catalog-api: `PUT /api/room-types/{id}/price` | bookings-api | `Rooms.PricePerNight` для номерів цього типу. `BookingRooms.PricePerNight` — ні, це знімок |
| `HotelRenamedEvent` | `hotel.renamed` | catalog-api: `PUT /api/hotels/{id}`, коли змінилася назва | bookings-api, reviews-api | `Rooms.HotelName`; `hotelName` у `reviews` і `discussions` |

## 1. Брокер і топологія

**AppHost:**

```csharp
var rabbit = builder.AddRabbitMQ("messaging")
    .WithDataVolume("stayhub-rabbitmq-data")   // черги й persistent-повідомлення між перезапусками
    .WithManagementPlugin()                    // Management UI (15672)
    .WithLifetime(ContainerLifetime.Persistent);
catalog.WithReference(rabbit).WaitFor(rabbit);   // publisher
bookings.WithReference(rabbit).WaitFor(rabbit);  // consumer
reviews.WithReference(rabbit).WaitFor(rabbit);   // consumer
```

Логін і пароль Management UI — у Dashboard: ресурс `messaging` → Parameters / Environment.

**Підключення** — `builder.AddEventBus()` у бібліотеці `src/StayHub.Messaging`:
- `builder.AddRabbitMQClient("messaging")` з пакета **Aspire.RabbitMQ.Client.v7** (RabbitMQ.Client **7.x**, асинхронний `IChannel`) реєструє `IConnection` (singleton) і health check;
- вбудоване трасування клієнта вимкнено, бо контекст передається вручну (розділ 4).

**Топологія** (`CatalogTopology`) оголошується в коді під час старту. Повторне оголошення безпечне.

```
catalog-events (topic, durable)
  ├─ room_type.*    → bookings.catalog-sync ─ x-dead-letter-exchange ─┐
  ├─ hotel.renamed  → bookings.catalog-sync                            ├─► catalog-events.dlx (direct)
  └─ hotel.renamed  → reviews.catalog-sync  ─ x-dead-letter-exchange ─┘      ├─ bookings.catalog-sync → bookings.catalog-sync.dlq
                                                                              └─ reviews.catalog-sync  → reviews.catalog-sync.dlq
```

- Окрема durable-черга на кожен сервіс-споживач: подія доходить до всіх сервісів (fan-out), а репліки одного сервісу ділять чергу між собою (competing consumers).
- DLX типу `direct`, `x-dead-letter-routing-key` дорівнює імені черги, тож відхилене повідомлення потрапляє лише в DLQ своєї черги.

## 2. Публікація

**Події** (`IntegrationEvents.cs`):
- незмінні `record`, назви в минулому часі;
- базовий `IntegrationEvent`: `EventId` (ідемпотентність), `OccurredAt`, `CorrelationId`, `SchemaVersion`;
- події самодостатні: споживач не звертається до Каталогу по додаткові дані.

**`RabbitMqEventPublisher`:**
- JSON у camelCase (`System.Text.Json`, той самий `MessagingJson.Options` у publisher і consumer);
- `BasicProperties`: `Persistent = true`, `ContentType = application/json`, `MessageId = EventId`, `Type = назва події`;
- заголовки `x-correlation-id`, `x-schema-version` і `traceparent`;
- канал із **publisher confirms**;
- кожна публікація логується: `Published {EventType} {EventId} to {Exchange}/{RoutingKey}`.

**Після збереження в БД.** У catalog-api публікацію робить декоратор `PublishingHotelService` / `PublishingRoomTypeService`. Ланцюг: метрики → **події** → кеш → BLL (`SaveChanges`).
- Подія відправляється лише після успішного `SaveChanges`; якщо збереження впало, події немає.
- Якщо після збереження недоступний брокер, запит не провалюється, а втрата події логується як Error.
- Повну гарантію дав би **Transactional Outbox** (як `IntegrationEventLogEF` в eShop) — подія в таблиці тієї ж транзакції плюс фоновий publisher. У цій роботі не реалізований.

## 3. Споживання

`EventConsumer` (BackgroundService, `src/StayHub.Messaging/EventConsumer.cs`):
1. Створює `IChannel`, оголошує свою чергу з DLX і DLQ, `BasicQosAsync(prefetchCount: 10)`.
2. `AsyncEventingBasicConsumer`, `BasicConsumeAsync(autoAck: false)`; коректна зупинка за `stoppingToken`, канал закривається в `StopAsync`.
3. Тип події береться з `BasicProperties.Type`, далі десеріалізація і **окремий обробник у scope повідомлення** (`IIntegrationEventHandler<T>`).
4. Рішення (`DeliveryPolicy`):

| Ситуація | Дія |
|---|---|
| успіх | `BasicAckAsync` |
| тимчасовий збій (БД, таймаут) | копія повідомлення з `x-retry-count + 1` публікується знову, оригінал підтверджується; **максимум 3 повтори** |
| вичерпані повтори | `BasicNackAsync(requeue: false)` → DLX → DLQ |
| некоректний JSON, невідомий тип, непідтримувана `x-schema-version` | одразу DLQ: від повтору це не зникне |

Чому повторна публікація, а не `requeue: true`: повернене в чергу повідомлення приходить без змін, тож заголовок-лічильник змінити неможливо.

**Реєстрація** (bookings-api):

```csharp
builder.AddEventBus();
builder.AddEventConsumer(CatalogTopology.BookingsSync, routes => routes
    .On<RoomTypePriceChangedEvent, RoomTypePriceChangedHandler>()
    .On<HotelRenamedEvent, HotelRenamedHandler>());
```

**Ідемпотентність і порядок подій:**
- **bookings-api** (`CatalogSyncRepository`):
  - `INSERT dbo.ProcessedEvents (EventId PK)` і `UPDATE dbo.Rooms` виконуються **в одній транзакції**;
  - порушення ключа 2627 означає дублікат: відкат і пропуск;
  - `UPDATE ... WHERE SyncedAt < @OccurredAt` — старіша подія, що прийшла пізніше, не перезапише новіші дані.
- **reviews-api** (`HotelRenamedHandler`): MongoDB у dev-контейнері працює без replica set, тож multi-document транзакцій немає. Тому:
  - перевірка `processed_events` (унікальний `_id = EventId`);
  - `UpdateMany` з умовою `hotelNameSyncedAt < OccurredAt` — сам по собі ідемпотентний і захищає від порядку;
  - запис `EventId`;
  - якщо падіння сталося між кроками, повторна доставка безпечно повторить оновлення.

## 4. Трасування через брокер

`TracePropagation` (ActivitySource `StayHub.Messaging`, підключений у ServiceDefaults):
- **publisher** створює span `catalog-events publish` (`ActivityKind.Producer`) і записує `traceparent` / `tracestate` у заголовки (W3C, `TraceContextPropagator`);
- **consumer** читає контекст із заголовків (значення приходять як `byte[]`) і створює span `bookings.catalog-sync process` (`ActivityKind.Consumer`) як нащадка;
- теги: `messaging.system`, `messaging.destination.name`, `messaging.message.id`, `stayhub.event.type`, `messaging.outcome`.

У результаті один trace: `PUT /api/room-types/1/price` (catalog-api) → `SELECT/UPDATE` → `catalog-events publish` → `bookings.catalog-sync process` (bookings-api) → `INSERT ProcessedEvents` / `UPDATE Rooms`. Паралельно йде `reviews.catalog-sync process` (reviews-api) → MongoDB `update`.

**Логи й метрики:**
- кожна обробка, повтор і DLQ логуються з `EventId`, `EventType`, `CorrelationId`, `Queue` і бізнес-контекстом (тіло події, id готелю й типу номера); збої — з повним stack trace;
- метрики (Meter `StayHub.Messaging`): `messaging.messages.processed` (теги `queue`, `event.type`, `outcome`) і gauge `messaging.dlq.depth`.

## 5. Перевірка

Перевірено на запущеній платформі (AppHost + RabbitMQ 4.1):

| Сценарій | Результат |
|---|---|
| Management UI | exchanges `catalog-events` (topic), `catalog-events.dlx` (direct); черги `bookings.catalog-sync`, `reviews.catalog-sync` (по 1 consumer, аргументи `x-dead-letter-*`) і їхні `.dlq` |
| `PUT /api/room-types/1/price` 1800 → 1950 | за кілька секунд `dbo.Rooms` (101, 102) = **1950**, а `BookingRooms.PricePerNight` лишився **1800** |
| перейменування готелю 1 | `Rooms.HotelName` і `hotelName` у відгуках оновлено; `BookingRooms.HotelName` — знімок, не змінено |
| та сама подія двічі (однаковий `EventId`) | одна обробка: у `ProcessedEvents` 1 запис, дані змінено один раз |
| `{not json` через Management UI | повідомлення в `bookings.catalog-sync.dlq` і `reviews.catalog-sync.dlq` |
| SQL Server зупинено під час обробки | 3 повтори (`x-retry-count = 3`), потім DLQ із заголовком `x-death: rejected` |
| bookings-api зупинено, ціну змінено двічі | 2 повідомлення чекають у durable-черзі `bookings.catalog-sync` (consumers = 0) і не губляться; після запуску сервісу consumer їх обробить (durable-черга + ручний ack) |

**Тести:**
- `tests/StayHub.Platform.Tests/MessagingTests.cs`:
  - події: `with` зберігає тип, camelCase, порівняння за значенням;
  - рішення ack / retry / DLQ;
  - `traceparent` проходить через «брокер» (той самий TraceId, span Consumer);
  - топологія;
  - **з реальним RabbitMQ** (`STAYHUB_TEST_RABBIT`): publish → consume, 1 + 3 спроби → DLQ, некоректний JSON → одразу DLQ;
- `tests/StayHub.Bookings.Tests/CatalogSyncTests.cs` (`STAYHUB_TEST_DB`): копія оновлюється один раз, знімок бронювання не змінюється, старіша подія ігнорується;
- `tests/StayHub.Reviews.Tests/HotelRenamedHandlerTests.cs` (`STAYHUB_TEST_MONGO`): назва оновлюється в усіх відгуках готелю, дублікат і старіша подія ігноруються.

**Скріншоти** (`docs/screenshots/lab-08/`):

![Management UI: exchanges і черги](docs/screenshots/lab-08/rabbitmq-queues.png)

![Trace HTTP → Publish → Consume → DB](docs/screenshots/lab-08/trace-event-flow.png)

![Повідомлення в DLQ](docs/screenshots/lab-08/dlq-message.png)

## 6. Контрольні питання (коротко)

- **gRPC чи події.** gRPC — коли відповідь потрібна зараз (Aggregator). Події — коли достатньо повідомити факт: сервіси розв'язані, споживач може бути тимчасово недоступний.
- **Eventual consistency.** Копії стають узгодженими не миттєво, а після обробки події. Джерело істини лишається в Каталогу.
- **Незмінні й самодостатні події.** Подія — факт, що вже стався. Споживачі обробляють її незалежно і не залежать від доступності Каталогу.
- **Publish-subscribe.** Exchange маршрутизує повідомлення за routing key у черги через bindings. Кожен сервіс має свою чергу.
- **Ідемпотентність.** Доставка at-least-once, тож та сама подія може прийти двічі.
- **Публікація після збереження.** Спершу `SaveChanges`, потім подія. Від втрати між ними захищає Transactional Outbox.
- **DLX.** Туди йдуть повідомлення, відхилені `Nack(requeue: false)`, з вичерпаними спробами або непридатні до обробки.
- **Повтор через повторну публікацію.** `requeue` не дає змінити заголовок-лічильник.
- **Трасування через брокер.** `traceparent` у заголовках повідомлення.
- **Retry чи DLQ.** Тимчасовий збій (БД, мережа) варто повторити. Постійний (некоректні дані) — одразу в DLQ.
