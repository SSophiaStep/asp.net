# StayHub — система бронювання готелів (мікросервіси на .NET)

## Лабораторні роботи в репозиторії

| № | Тема | Гілка | Документація |
|---|---|---|---|
| 01 | Проєктування баз даних для мікросервісної архітектури (3 БД: Booking, Catalog, Reviews) | `lab-01` | [docs/lab-01/README.md](docs/lab-01/README.md) |
| 02 | Booking API: тришарова архітектура на ADO.NET та Dapper + .NET Aspire | `lab-02` | [docs/lab-02/README.md](docs/lab-02/README.md) |
| 03 | Catalog API: тришарова архітектура на EF Core (Code-First) | `lab-03` | [docs/lab-03/README.md](docs/lab-03/README.md) |
| 04 | Reviews API: Clean Architecture + CQRS (MediatR) + MongoDB | `lab-04` | [docs/lab-04/README.md](docs/lab-04/README.md) |
| 05 | Мікросервісна платформа: .NET Aspire, YARP Gateway, Aggregator, OpenTelemetry, Serilog | `lab-05` | [docs/lab-05/README.md](docs/lab-05/README.md) |
| 06 | **gRPC-виклики та дворівневе кешування (Memory + Redis)** | `lab-06` | цей файл (нижче) |

> З Лаб. 05 сервіси лежать у `src/Services/…`. Шляхи в документації попередніх лаб відповідають стану їхніх гілок.

---


# Лаб. 06 — gRPC-виклики та дворівневе кешування

**Практичне заняття № 06.** gRPC-виклики та кешування у мікросервісній архітектурі.

Платформа з Лаб. 05 отримала:
- **дворівневий кеш у catalog-api**: L1 — `IMemoryCache`, L2 — Redis, далі SQL Server;
- **gRPC-контракти** (`.proto`) у трьох сервісах;
- **Aggregator на gRPC**: паралельні виклики через HTTP/2 і кеш складених відповідей у Redis;
- **телеметрію gRPC і кешу**: spans, структуровані логи, метрики `cache.hits` / `cache.misses`.

## 1. Інфраструктура

```powershell
dotnet run --project src/StayHub.AppHost
```

| Ресурс | Що змінилося |
|---|---|
| `redis` | новий: `AddRedis("redis").WithDataVolume(...)`, `ContainerLifetime.Persistent` |
| `catalog-api` | `WithReference(redis).WaitFor(redis)` — L2-кеш |
| `aggregator` | `WithReference(redis).WaitFor(redis)` — кеш агрегованих відповідей |
| `bookings-api`, `catalog-api`, `reviews-api` | другий endpoint `grpc`: `WithHttpEndpoint(name: "grpc", env: "GRPC_PORT")` |

**Чому окремий gRPC-endpoint.** gRPC працює поверх HTTP/2. Без TLS Kestrel не може узгодити HTTP/1.1 і HTTP/2 на одному порту, бо ALPN працює лише з TLS. Тому:
- REST і Swagger лишаються на основному порту (HTTP/1.1);
- gRPC отримує окремий порт «лише HTTP/2» (h2c).

Це робить `builder.AddGrpcEndpoint()` зі ServiceDefaults: порт береться з `GRPC_PORT`, протокол — `HttpProtocols.Http2`. Без Aspire порти задані в `launchSettings.json`: bookings 5081, catalog 5091, reviews 5101.

Рядок підключення Redis Aspire передає як `ConnectionStrings__redis`, тож у `appsettings` його немає.

## 2. Кешування в catalog-api

Код: `src/Services/Catalog/StayHub.Catalog.Bll/Caching/`.

```
запит → L1 IMemoryCache ──hit──► відповідь
            │ miss
            ▼
        L2 Redis ──hit──► заповнити L1 → відповідь
            │ miss
            ▼
        SQL Server → записати L2 і L1 → відповідь
```

| Що | Реалізація |
|---|---|
| L1 | `AddMemoryCache(o => { o.SizeLimit = 10_000; o.CompactionPercentage = 0.25; o.TrackStatistics = true; })`. Кожен запис має `Size`, `SlidingExpiration` + `AbsoluteExpiration`, `Priority`. |
| L2 | `builder.AddRedisDistributedCache("redis")` → `IDistributedCache`. DTO серіалізуються в `System.Text.Json`, ключі мають префікс `catalog:`. |
| Дворівневий cache-aside | `TwoLevelCache.GetOrCreateAsync`: L1 → L2 → БД, рівні заповнюються на зворотному шляху. Ручна реалізація, щоб було видно механізм (аналог `HybridCache`). |
| Без змін бізнес-логіки | Декоратори `CachedHotelService`, `CachedRoomTypeService`, `CachedAmenityService` над сервісами Лаб. 03. REST і gRPC викликають ті самі інтерфейси, тож кеш спільний для обох протоколів. |
| Інвалідація | Одразу після успішного `SaveChanges`, синхронно: видаляються картка готелю й тип номера, а `catalog:hotels:list-version` отримує нову версію (масова інвалідація всіх сторінок списку). Причина пишеться в лог (`Cache invalidated ..., reason HotelUpdated`). |
| Graceful degradation | Збій Redis логується, L2 вимикається на 30 с, запит обслуговується з L1 і БД. Таймаути Redis короткі (1–2 с). `/health` показує `Degraded`, а не `Unhealthy`. |
| Прогрівання | `CacheWarmupService` (BackgroundService) завантажує перші 20 опублікованих готелів і довідник зручностей одразу після старту, далі кожні 5 хв. |

**TTL за типом даних** (`CacheProfiles`). L1 завжди коротший за L2: інакше застаріла копія в пам'яті однієї репліки переживе оновлення, яке інші вже побачили в Redis.

| Дані | Ключ | L1 | L2 |
|---|---|---|---|
| картка готелю | `catalog:hotel:{id}` | 2 хв (sliding 45 с) | 10 хв |
| сторінка списку | `catalog:hotels:v{версія}:{хеш параметрів}` | 30 с | 2 хв |
| тип номера | `catalog:room-type:{id}` | 1 хв (sliding 30 с) | 5 хв |
| довідник зручностей | `catalog:amenities:all` | 5 хв | 1 год (absolute) |

**Метрики** (Meter `StayHub.Catalog.Cache`; ServiceDefaults підписується на `StayHub.*`):
- `cache.hits` і `cache.misses` з тегом `cache.level` (`L1` / `L2`) → hit ratio окремо для пам'яті й Redis;
- `cache.invalidations` (тег `reason`), `cache.errors`, `cache.operation.duration`;
- gauge `cache.l1.entries` і `cache.l1.size`.

Статистику L1 (entries, size, hits, misses, hitRatio) і стан L2 показує `/health` (перевірка `catalog-cache`).

## 3. gRPC-контракти й сервіси

| Сервіс | Контракт | RPC |
|---|---|---|
| bookings-api | `Protos/bookings.proto` (`stayhub.bookings.v1`) | `GetBooking`, `GetRoomsByIds` |
| catalog-api | `Protos/catalog.proto` (`stayhub.catalog.v1`) | `GetHotel`, `GetHotelsByIds` |
| reviews-api | `Protos/reviews.proto` (`stayhub.reviews.v1`) | `GetHotelRating`, `GetLatestReviews` |

**Контракти:**
- `proto3`, `package` з версією, `csharp_namespace`, коментарі;
- гроші — `DecimalValue { units, nanos }` без втрати точності;
- дати — `google.protobuf.Timestamp` (`import`);
- `map<string,double>` для підоцінок;
- `optional string title` — щоб відрізнити «немає заголовка» від порожнього рядка.

**Номери полів після публікації не змінюються.** Саме вони, а не імена, визначають бінарний формат. Якщо на сервері поміняти номер поля, старий клієнт прочитає значення як невідоме поле й отримає порожнє значення. Нове поле отримує новий номер, видалене позначається `reserved`.

**Підключення в `.csproj`:** у сервісі `<Protobuf Include="Protos\catalog.proto" GrpcServices="Server" />`, в Aggregator — ті самі файли з `GrpcServices="Client"`.

**Реалізація** (`Grpc/*GrpcService.cs`):
- сервіси наслідують згенерований базовий клас і є адаптерами над BLL / MediatR, як контролери;
- вхідні дані валідуються → `InvalidArgument`;
- доменні винятки → `NotFound` / `InvalidArgument`, решта → `Internal` без деталей;
- реєстрація: `AddGrpc(o => o.Interceptors.Add<GrpcLoggingInterceptor>())` + `MapGrpcService<T>()`.

`GrpcLoggingInterceptor` (ServiceDefaults) логує `gRPC {GrpcMethod} from {Peer}: {GrpcStatus} in {ElapsedMs} ms`. Помилки логуються з винятком і статусом.

## 4. Aggregator на gRPC

**Клієнти:**
- `AddGrpcClient<CatalogService.CatalogServiceClient>(o => o.Address = new("http://_grpc.catalog-api"))` — адреса за логічним іменем і endpoint `grpc`, реальну адресу підставляє service discovery;
- gRPC-клієнти створює та сама фабрика `HttpClient`, тож resilience і `CorrelationIdHandler` зі ServiceDefaults діють і тут;
- `X-Correlation-Id` потрапляє в метадані кожного gRPC-виклику без окремого коду;
- HTTP/2-з'єднання одне й мультиплексує паралельні виклики.

**Агрегація** (`AggregationService`):
- `GetBooking`, потім `GetRoomsByIds` — один виклик на всі номери замість N HTTP-запитів у Лаб. 05;
- далі **паралельно** (`Task.WhenAll`): `GetHotelsByIds` і для кожного готелю `GetHotelRating` + `GetLatestReviews`;
- кожен виклик має `CancellationToken` і gRPC-дедлайн 3 с;
- `RpcException` з `Unavailable` / `DeadlineExceeded` (та інші збої) → попередження у `warnings`, а не 500.

**Кеш агрегованих відповідей** (`AggregateCache`, Redis):
- ключі `aggregator:booking:{id}:full`, `aggregator:hotel:{id}:overview`;
- перевіряється **до** gRPC-викликів;
- TTL 30 с — коротший, ніж кеші сервісів (2–10 хв);
- часткові відповіді не кешуються;
- метрики `cache.hits` / `cache.misses` (Meter `StayHub.Aggregator.Cache`).

**Порівняння HTTP і gRPC** — `GET /api/aggregator/bookings/1/full` через Gateway, 50 запитів після прогріву. Кеш агрегатора вимкнено (Redis зупинено), тобто міряється саме збирання відповіді:

| Варіант | Середнє | Медіана | p95 |
|---|---|---|---|
| Лаб. 05 — HTTP REST (JSON, 4 HTTP-виклики) | 53,1 мс | 51,1 мс | 70,2 мс |
| **Лаб. 06 — gRPC** (protobuf, HTTP/2, 5 викликів, 3 з них паралельно) | **39,3 мс** | **36,6 мс** | **56,9 мс** |
| Лаб. 06 — попадання в кеш агрегатора | ≈ 7 мс | — | — |

gRPC швидший приблизно на 26 %. Причини:
- бінарний protobuf замість JSON;
- одне постійне HTTP/2-з'єднання на сервіс замість окремих з'єднань;
- пакетні RPC (`GetRoomsByIds`, `GetHotelsByIds`).

Частина виграшу йде від L1-кешу каталогу. Повторний запит з кешем агрегатора не робить жодного gRPC-виклику.

## 5. Перевірка (самоперевірка з умови)

| Перевірка | Результат |
|---|---|
| Двічі запитати `GET /api/hotels/1` | другий запит ≈ 4 мс, у trace немає SQL-span (L1 hit) |
| `PUT /api/hotels/3`, потім `GET` | повертається нова назва (кеш інвалідовано) |
| Зупинити Redis | catalog-api відповідає 200 з L1 і БД; aggregator — 200 (перший запит ≈ 1 с через таймаут, далі як без кешу); `/health` catalog — `Degraded` |
| Зупинити reviews-api | aggregator — 200 з `warnings` і `"reviews-api": "unavailable"` (тести `AggregationServiceTests`, `AggregatorApiTests`) |
| `GetHotel` з неіснуючим id | `NotFound` (тест `GrpcTests`), aggregator → 404 |

**Тести:**
- `tests/StayHub.Catalog.Tests/CacheTests.cs`: L1 hit без БД, L2 hit заповнює L1 іншої «репліки», інвалідація обох рівнів, збій Redis → БД і `Degraded`, `SizeLimit`, декоратор віддає кеш до `UpdateAsync` і свіжі дані після, версія списків;
- `tests/StayHub.Catalog.Tests/GrpcTests.cs`: gRPC через TestServer — точні ціни, `NotFound`, `InvalidArgument`, пропуск відсутніх id;
- `tests/StayHub.Platform.Tests`: фейковий gRPC-сервер на рівні `HttpMessageHandler`.
  - паралельність (бар'єр);
  - `Unavailable` і `DeadlineExceeded` → попередження;
  - CorrelationId і HTTP/2 у кожному виклику;
  - service discovery endpoint `grpc`;
  - кешування повної відповіді (повторний запит без gRPC) і відсутність кешу для часткової.

**Скріншоти** (`docs/screenshots/lab-06/`):

![Повторний запит без SQL-span](docs/screenshots/lab-06/trace-cache-hit.png)

![Trace агрегувального запиту з gRPC-spans](docs/screenshots/lab-06/trace-grpc.png)

![Метрика попадань у кеш](docs/screenshots/lab-06/metrics-cache.png)

## 6. Контрольні питання (коротко)

- **gRPC проти REST.** gRPC використовує бінарні повідомлення (менші й швидші в серіалізації), строгий контракт `.proto` і HTTP/2. HTTP/2 мультиплексує паралельні виклики через одне з'єднання і стискає заголовки. Без HTTP/2 gRPC не працює.
- **Локальний чи розподілений кеш.** Локальний — наносекунди, але окремий у кожної репліки й обмежений пам'яттю процесу. Розподілений спільний для всіх реплік, але кожне звернення — мережевий виклик.
- **Дворівневий кеш.** Спершу L1, потім L2, потім БД. L1 коротший, щоб після оновлення в Redis пам'ять реплік швидко «наздогнала».
- **Cache-aside.** Застосунок сам читає кеш, при промаху — БД, і записує результат у кеш. Після запису в БД ключі одразу видаляються.
- **Сумісність protobuf.** Поля ідентифікуються номерами; невідомі поля ігноруються. Тому додавати нові поля безпечно, а міняти номери — ні.
- **CorrelationId у gRPC.** gRPC-клієнт використовує `HttpClient` з фабрики, а `CorrelationIdHandler` додає заголовок, який і є метаданими gRPC.
- **Трасування gRPC.** Клієнтський span створює HttpClient-інструментація, серверний — ASP.NET Core. `traceparent` іде в заголовках HTTP/2, тому span-и утворюють одне дерево.
- **Часткова відповідь у кеші.** «Дірка» трималася б весь TTL навіть після відновлення сервісу.
