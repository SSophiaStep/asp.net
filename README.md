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
| 07 | **Резильєнтність (Polly), бізнес-метрики та Health Checks** | `lab-07` | цей файл (нижче) |

> З Лаб. 05 сервіси лежать у `src/Services/…`. Шляхи в документації попередніх лаб відповідають стану їхніх гілок.

---



# Лаб. 07 — Резильєнтність, бізнес-метрики та Health Checks

**Практичне заняття № 07.** Резильєнтність, метрики та Health Checks у мікросервісній архітектурі.

Результат:
- тимчасові збої поглинаються повторами, систематичні розмикають circuit breaker;
- для критичних сервісів (bookings, catalog) і некритичного (reviews) діють різні політики;
- недоступний Redis не ламає сервіс;
- бізнес-операції видно в метриках;
- кожен сервіс має liveness і readiness з деталями, а Dashboard показує стан усіх ресурсів.

## 1. Resilience

**Базова політика для всіх клієнтів** (ServiceDefaults → `ConfigureHttpClientDefaults`):
- `AddStandardResilienceHandler(o => o.Retry.DisableForUnsafeHttpMethods())` — POST/PUT/PATCH/DELETE не повторюються;
- `SelectPipelineByAuthority()` — свій pipeline і circuit breaker на кожен сервіс;
- обробник діє і для typed `HttpClient`, і для gRPC-клієнтів, бо вони створюються тією ж фабрикою.

**gRPC-клієнти Aggregator** (`src/StayHub.Aggregator/Resilience/ServicePolicies.cs`). Метод `AddResilientGrpcClient`:
1. Retry за **gRPC-статусами** — `ConfigureChannel` → `ServiceConfig` / `MethodConfig` / `RetryPolicy`, `RetryableStatusCodes = { Unavailable, ResourceExhausted }`, експоненційний backoff з jitter. gRPC повертає помилки статусом у трейлерах з HTTP 200, тому HTTP-обробник їх не бачить.
2. `RemoveAllResilienceHandlers()`, потім власний `AddStandardResilienceHandler()` — **без нашарування** на обробник зі ServiceDefaults.
3. HTTP-повтори для gRPC вимкнені: усі gRPC-виклики — POST, `DisableForUnsafeHttpMethods`. Повтори не множаться з gRPC retry, а HTTP-обробник дає таймаути й circuit breaker.
4. Circuit breaker логує переходи:
   - `OnOpened` → Error `Circuit for reviews-api OPENED ...`;
   - `OnHalfOpened` → Warning;
   - `OnClosed` → Information.
5. Дедлайн gRPC-виклику дорівнює загальному таймауту політики.

**Обґрунтування параметрів:**

| Параметр | bookings-api, catalog-api (**критичні**) | reviews-api (**некритичний**) | Чому |
|---|---|---|---|
| gRPC `MaxAttempts` | 4 (backoff 0,2 → 2 с) | 2 (0,1 → 0,5 с) | без бронювання / готелю картки немає — варто зачекати; без відгуків буде часткова відповідь |
| HTTP retry | 3 / 1 спроба для ідемпотентних, jitter, вимкнено для POST | 1 | для gRPC повторює gRPC retry |
| Таймаут спроби | 2 с | 1 с | читання з кешу / індексу — десятки мс; 1–2 с покривають холодний старт |
| Загальний таймаут = gRPC-дедлайн | 8 с | 3 с | ≈ спроба × спроби + затримки; некритичний «швидко здається» |
| `FailureRatio` | 0,3 | 0,5 | критичний — чутливіший: краще швидко зупинити каскад |
| `MinimumThroughput` | 5 | 4 | навчальний стенд з малим трафіком (за замовчуванням 100 не спрацює) |
| `SamplingDuration` | 20 с | 10 с | ≥ 2 × таймаут спроби (вимога валідації Polly) |
| `BreakDuration` | 15 с | 30 с | некритичний сервіс не «добиваємо», поки він відновлюється |

**Redis — graceful degradation:**
- catalog-api (`TwoLevelCache`, Лаб. 06): будь-яка помилка Redis перехоплюється й логується (`Distributed cache (L2) ... failed — Redis skipped ..., reading from database`), L2 вимикається на 30 с, читання йде з L1 і БД;
- Aggregator (`AggregateCache`) працює так само;
- таймаути Redis короткі (1–2 с), тож кеш не на критичному шляху.

**Метрики resilience:** `AddMeter("Polly")` у ServiceDefaults. Доступні `resilience.polly.strategy.events` (тег `event.name`: `OnRetry`, `OnCircuitOpened`, `OnCircuitClosed`, `OnTimeout`), `resilience.polly.strategy.attempt.duration`, `resilience.polly.pipeline.duration`. Фільтр — `pipeline.name`.

## 2. Бізнес-метрики

Кожен клас метрик — Singleton, створений через `IMeterFactory`. Meter названо за сервісом і додано в ServiceDefaults (`AddMeter`). Лічильники зростають лише після успіху, тривалість пишеться для всіх виконань із тегом `status`.

| Meter | Counter | Histogram (мс) | ObservableGauge |
|---|---|---|---|
| `StayHub.Bookings.Api` | `bookings.created` (`booking.status`, `booking.rooms`), `bookings.status_changed`, `payments.registered` (`payment.method`, `payment.replay`), `payments.amount` | `bookings.operation.duration` (`operation`, `status`) | `bookings.operations.in_flight` |
| `StayHub.Catalog.Api` | `hotels.changed` (`change`), `room_types.price_changed` (`direction`) | `catalog.operation.duration` | `catalog.operations.in_flight` |
| `StayHub.Reviews.Api` | `reviews.created` (`review.rating`, `review.verified`), `reviews.moderated` (`action`), `discussions.messages.posted` | `reviews.request.duration` (`request`, `kind`, `status`) | `reviews.requests.in_flight` |
| `StayHub.Aggregator` | `aggregator.requests` (`endpoint`, `result`), `aggregator.partial_responses` (`service`) | `aggregator.request.duration` | `aggregator.requests.in_flight` |
| `StayHub.Catalog.Cache` (Лаб. 06) | `cache.hits`, `cache.misses` (`cache.level`) | `cache.operation.duration` | `cache.l1.entries`, `cache.l1.size` |

Метрики додано без змін бізнес-логіки:
- bookings і catalog — декоратори `MeteredBookingService`, `MeteredPaymentService`, `MeteredHotelService`, `MeteredRoomTypeService`;
- reviews — `MetricsBehavior` у конвеєрі MediatR.

**Кардинальність:** теги беруться лише з малих наборів значень (статуси, операції, способи оплати, рейтинг 1..5). Ідентифікаторів бронювань, гостей чи запитів у тегах немає.

## 3. Health checks

| Сервіс | Перевірка | Статус збою | Теги |
|---|---|---|---|
| bookings-api | `bookings-db` — SQL Server `SELECT 1`, таймаут 5 с (з'єднання 3 с) | Unhealthy | `database`, `sql`, `ready` |
| catalog-api | `catalog-db` — SQL Server `SELECT 1` | Unhealthy | `database`, `sql`, `ready` |
| catalog-api | `redis-cache` — Redis `PING`, 3 с | **Degraded** | `cache`, `redis`, `ready` |
| catalog-api | `catalog-cache` — статистика L1 (hits, misses, hitRatio) і стан L2 | Degraded | `cache` |
| reviews-api | `reviews-db` — MongoDB `ping`, 5 с | Unhealthy | `database`, `mongodb`, `ready` |
| aggregator | `bookings-api`, `catalog-api` — gRPC `grpc.health.v1.Health/Check`, дедлайн 2 с | Unhealthy | `grpc`, `downstream`, `ready` |
| aggregator | `reviews-api` — те саме | **Degraded** (некритичний) | `grpc`, `downstream`, `ready` |
| aggregator | `redis-cache` | Degraded | `cache`, `redis`, `ready` |
| усі | `self` | — | `live` |

- Сервіси підтримують стандартний **gRPC Health Checking Protocol**: `AddGrpcHealthChecks(o => o.Services.Map("", r => r.Tags.Contains("ready")))` + `MapGrpcHealthChecksService()`. Aggregator перевіряє їх власним `GrpcServiceHealthCheck` через `Health.HealthClient`.
- Вбудовані health checks Aspire-інтеграції Redis вимкнено (`DisableHealthChecks`), бо вони дали б Unhealthy.

**Endpoints** (ServiceDefaults, **в усіх середовищах** — знадобляться пробам Kubernetes у Лаб. 10):

| Endpoint | Що перевіряє | Кому |
|---|---|---|
| `/health/live` (і `/alive`) | лише процес (тег `live`), < 100 мс | liveness: збій → перезапуск |
| `/health/ready` | залежності з тегом `ready`, JSON з деталями | readiness: збій → виключення з балансування |
| `/health` | усі перевірки, JSON | AppHost: `WithHttpHealthCheck("/health")` → статус у Dashboard, `WaitFor` чекає Healthy |

Приклад відповіді `/health/ready` catalog-api при зупиненому Redis (HTTP 200):

```json
{ "status": "Degraded", "totalDurationMs": 3004.1,
  "checks": [ { "name": "catalog-db", "status": "Healthy", "tags": ["database","sql","ready"] },
              { "name": "redis-cache", "status": "Degraded", "error": "RedisConnectionException", "tags": ["cache","redis","ready"] } ] }
```

## 4. Перевірка

Перевірено на запущеній платформі (AppHost):

| Сценарій | Результат |
|---|---|
| Усі ресурси запущені | `/health/ready`: bookings, catalog, reviews, aggregator — `Healthy` |
| Зупинено Redis | catalog `/health/ready` → **200 Degraded** (`redis-cache: Degraded`), `GET /api/hotels/4` → 200 |
| Зупинено SQL Server | bookings `/health/live` → **200**, `/health/ready` → **503** за 3 с |
| Зупинено reviews-api | перший запит до aggregator — 200 з `warnings` за 2,2 с (повтор + таймаут); після серії збоїв circuit breaker розімкнений — наступні запити 200 з `warnings` за 13–45 мс без звернень до reviews-api |

**Тести** (`tests/StayHub.Platform.Tests/ResilienceTests.cs`, `AggregatorApiTests.cs`):
- два тимчасові `Unavailable` поглинаються gRPC retry (3 спроби, клієнт без попереджень);
- circuit breaker reviews-api розмикається й далі не викликає сервіс;
- політики відповідають критичності, таймаути валідні;
- `aggregator.requests` (`complete` / `partial` / `not_found`), `aggregator.partial_responses`, тривалість для успіху й 404 (`MetricCollector`);
- `/health/ready` з JSON по кожній залежності; reviews-api недоступний → Degraded (200), catalog-api недоступний → Unhealthy (503), `/health/live` → 200.

**Скріншоти** (`docs/screenshots/lab-07/`):

![OnRetry / OnCircuitOpened](docs/screenshots/lab-07/polly-events.png)

![Бізнес-метрика](docs/screenshots/lab-07/business-metric.png)

![/health/ready Degraded при зупиненому Redis](docs/screenshots/lab-07/ready-degraded.png)

![Resources зі статусами](docs/screenshots/lab-07/resources.png)

## 5. Контрольні питання (коротко)

- **Standard Resilience Handler.** Від зовнішньої стратегії до внутрішньої: rate limiter → загальний таймаут → retry → circuit breaker → таймаут спроби.
- **Jitter.** Випадкове зміщення затримок розносить повтори клієнтів у часі, тож сервіс після збою не отримує всі повтори одночасно (thundering herd).
- **Circuit breaker:**
  - стандартні налаштування — 10 % збоїв при ≥ 100 запитах за 30 с, розімкнений 5 с; змінюються під SLA і трафік;
  - стани: Closed → (поріг збоїв) → Open → (BreakDuration) → Half-Open → пробний запит → Closed або знову Open.
- **gRPC і HTTP-retry.** Статус gRPC приходить у трейлерах з HTTP 200, тому потрібна retry-політика каналу gRPC.
- **Повторний AddStandardResilienceHandler.** Обробники нашаруються: повтори множаться, а таймаути конфліктують. Спершу `RemoveAllResilienceHandlers`.
- **Counter, Histogram, Gauge.** Counter — накопичення подій; Histogram — розподіл значень (затримки); Gauge — знімок поточного стану.
- **Кардинальність.** Кожна комбінація тегів — окремий часовий ряд. Id користувача в тегах дасть мільйони рядів.
- **Liveness і readiness.** Liveness перевіряє, чи живий процес (збій → перезапуск). Readiness перевіряє, чи можна давати трафік (збій → виключення з балансування).
- **Redis Degraded.** Кеш необов'язковий, і сервіс працює з БД. Unhealthy без потреби вимкнув би сервіс із балансування.
