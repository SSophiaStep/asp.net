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
| 08 | Подієва мікросервісна архітектура з RabbitMQ | `lab-08` | [docs/lab-08/README.md](docs/lab-08/README.md) |
| 09 | Автентифікація й авторизація: ASP.NET Identity + JWT, Duende IdentityServer, Keycloak + Pulumi | `lab-09` | [docs/lab-09/README.md](docs/lab-09/README.md) |
| 10 | **Розгортання в Kubernetes: aspirate, Dockerfile, Deployment, Service, ConfigMap, Secret** | `lab-10` | цей файл (нижче) |

> З Лаб. 05 сервіси лежать у `src/Services/…`. Шляхи в документації попередніх лаб відповідають стану їхніх гілок.

---




# Лаб. 10 — Розгортання мікросервісів у Kubernetes

**Практичне заняття № 10.** Платформу StayHub (Лаб. 05–09) розгорнуто в Kubernetes (Docker Desktop) двома способами.

| Спосіб | Що | Де |
|---|---|---|
| **A. Автоматично** | aspirate читає AppHost і генерує маніфести для **всієї** платформи: інфраструктура, сервіси, Gateway, Aggregator, Identity | [`aspirate-output/`](aspirate-output) |
| **B. Вручну** | власні Dockerfile + YAML для `catalog-api` і `gateway`: розуміння кожного рядка | [`k8s/manual/`](k8s/manual), Dockerfile у проєктах |

Порівняння: aspirate бере з AppHost усе, що Aspire знає про систему — залежності, адреси, рядки підключення, змінні OpenTelemetry. Ручні маніфести додають те, чого AppHost не описує: 2 репліки, probes, ресурси, Job міграцій.

## 0. Підготовка

- Docker Desktop → Settings → Kubernetes → **Enable Kubernetes**.
- Перевірка: `kubectl get nodes` → вузол `docker-desktop` у статусі Ready.
- `kubectl config use-context docker-desktop`.
- aspirate: `dotnet tool install -g aspirate` (aspirate 9.x потребує .NET 9 SDK поряд із .NET 8).

## A. aspirate: маніфести з AppHost

```bash
cd src/StayHub.AppHost
aspirate init --non-interactive                       # одноразово (реєстр не вказуємо — образи локальні Docker Desktop)
aspirate build --non-interactive --container-image-tag v1   # образи всіх проєктів (dotnet publish /t:PublishContainer)
aspirate generate -o ../../aspirate-output --skip-build --non-interactive \
  --image-pull-policy IfNotPresent --container-image-tag v1 --include-dashboard \
  --secret-password <пароль стану aspirate> -pa sql-password=<пароль SQL>
cd ../..
cp src/StayHub.AppHost/manifest.json aspirate-output/aspire-manifest.json
SQL_PASSWORD=<пароль SQL> python3 scripts/aspirate-secrets.py    # секрети → .*.secrets (поза git)
kubectl apply -k aspirate-output
kubectl get pods,svc
kubectl port-forward service/gateway 8080:5000        # Service gateway: port 5000 (як в AppHost) → targetPort 8080
```

Що згенеровано (`kubectl kustomize aspirate-output`: 58 об'єктів):
- **Інфраструктура — StatefulSet + Service** (дані в PVC з тими самими іменами volumes, що в AppHost):
  - `sql`, `identityserver-sql` — SQL Server;
  - `mongo`, `redis`;
  - `messaging` — RabbitMQ;
  - `keycloak`.
- **Сервіси — Deployment + Service + ConfigMap** `<name>-env` + Secret `<name>-secrets`:
  - `bookings-api`, `catalog-api`, `reviews-api`, `payments-api`;
  - `aggregator`, `gateway`, `auth-service`, `identityserver`.
- **Aspire Dashboard** (`dashboard.yaml`) — OTLP-приймач для трейсів і метрик у кластері.
- **Адреси між сервісами** — DNS-імена Services у тому самому форматі, що й під Aspire (`services__keycloak__http__0=http://keycloak:8080`). Код не змінювався.

**Відкритих секретів у репозиторії немає.**
- aspirate 9 кладе значення згенерованих параметрів-секретів (`Jwt__SecretKey`, паролі) у `configMapGenerator` відкритим текстом. Рядки підключення він пише лише під час `aspirate apply`.
- [`scripts/aspirate-secrets.py`](scripts/aspirate-secrets.py) обчислює всі змінні, що посилаються на параметр-секрет або рядок підключення, з Aspire-маніфесту (`aspirate-output/aspire-manifest.json`).
- Скрипт прибирає їх із ConfigMap і пише у `aspirate-output/<name>/.<name>.secrets` → `secretGenerator` → Kubernetes Secret.
- Значення параметрів беруться зі змінних оточення (`JWT_SECRET`, `SQL_PASSWORD`, ...) або генеруються один раз у `aspirate-output/.parameters.secrets`.
- Усі `.secrets` і `aspirate-state.json` — у `.gitignore`.
- Скрипт також додає liveness / readiness probes до Deployment проєктів і запускає Keycloak у dev-режимі (`start-dev`, HTTP).

## B. Ручне розгортання: catalog-api + gateway

### Dockerfile (багатоетапні)

[`src/Services/Catalog/StayHub.Catalog.Api/Dockerfile`](src/Services/Catalog/StayHub.Catalog.Api/Dockerfile), [`src/StayHub.ApiGateway/Dockerfile`](src/StayHub.ApiGateway/Dockerfile):
- `build` — `mcr.microsoft.com/dotnet/sdk:8.0`:
  - спочатку `Directory.Build.props` і `.csproj` усіх залежних проєктів → `dotnet restore` окремим шаром, що кешується, доки не змінюються залежності;
  - потім вихідний код → `dotnet build` → `dotnet publish`.
- `final` — `mcr.microsoft.com/dotnet/aspnet:8.0` (~200 МБ, без SDK), порт 8080, непривілейований `$APP_UID`.
- Контекст — корінь репозиторію: потрібні `Directory.Build.props` і спільні проєкти `ServiceDefaults`, `Security`, `Messaging`. `.dockerignore` відсікає `bin/obj`, тести, документацію.

```bash
docker build -t catalog-api:v1 -f src/Services/Catalog/StayHub.Catalog.Api/Dockerfile .
docker build -t gateway:v1     -f src/StayHub.ApiGateway/Dockerfile .
docker images | grep -E "catalog-api|gateway"      # catalog-api ~370 МБ, gateway ~340 МБ (SDK-образ ~800 МБ)
```

### Маніфести [`k8s/manual/`](k8s/manual)

| Файл | Що |
|---|---|
| `catalog-api-deployment.yaml` | Deployment, **replicas: 2**, `image: catalog-api:v1`, `imagePullPolicy: IfNotPresent`, `containerPort: 8080`, `startupProbe` + **`livenessProbe /health/live`** + **`readinessProbe /health/ready`**, `envFrom: configMapRef catalog-config + secretRef catalog-secrets`, resources |
| `catalog-api-service.yaml` | **ClusterIP**, `selector: app: catalog-api`, `port: 80 → targetPort: 8080` |
| `catalog-api-configmap.yaml` | `catalog-config`: середовище, вимкнені міграції під час старту, issuer / audience JWT |
| `catalog-db-migrate-job.yaml` | Job: той самий образ з `--migrate-only` застосовує міграції EF Core один раз. 2 репліки не запускають міграції паралельно |
| `gateway-deployment.yaml`, `gateway-service.yaml` | Gateway: 2 репліки, probes, ClusterIP 80 → 8080 |
| `gateway-configmap.yaml` | `gateway-config`: **`services__catalog-api__http__0: "http://catalog-api"`** та інші сервіси — DNS-імена Services, формат Aspire з Лаб. 05 |
| `sqlserver.yaml` | SQL Server для каталогу (Deployment + Service `sqlserver`) |
| `kustomization.yaml` | `kubectl apply -k k8s/manual` |

**Секрети — лише через kubectl, у YAML репозиторію їх немає:**

[`scripts/k8s-secrets.sh`](scripts/k8s-secrets.sh) викликає `kubectl create secret generic sqlserver-secrets / catalog-secrets / gateway-secrets` з рядком підключення і `Jwt__SecretKey`. Вони підключаються через `envFrom.secretRef`.

```bash
export SQL_PASSWORD='<складний пароль>'  JWT_SECRET='<jwt-secret з Лаб. 09, ≥ 32 символи>'
./scripts/k8s-secrets.sh
kubectl apply -f k8s/manual/          # або kubectl apply -k k8s/manual
kubectl get pods -w                   # sqlserver → Job catalog-db-migrate Completed → catalog-api ×2, gateway ×2 Running/Ready
kubectl get svc                       # catalog-api, gateway, sqlserver — ClusterIP
kubectl describe pod -l app=catalog-api        # Liveness / Readiness, Events
kubectl logs -l app=catalog-api --tail=20      # JSON-логи Serilog

kubectl port-forward service/gateway 8080:80
TOKEN=$(python3 scripts/dev-token.py guest)     # JWT у форматі Auth Service, підписаний JWT_SECRET
curl -i http://localhost:8080/api/products                                  # 401 — Gateway валідує JWT
curl -H "Authorization: Bearer $TOKEN" http://localhost:8080/api/products   # 200 — список готелів
```

`/api/products` — маршрут Gateway (`PathPattern` → `/api/hotels`). Каталог StayHub — це готелі (products-api у термінах Лаб. 09).

### Контрольні перевірки

| Перевірка | Команда | Очікування |
|---|---|---|
| Поди Ready | `kubectl get pods` | `catalog-api` ×2 і `gateway` ×2 — `1/1 Running` |
| Запит через Gateway | `curl -H "Authorization: Bearer $TOKEN" localhost:8080/api/products` | 200, готелі з БД |
| Самовідновлення | `kubectl delete pod <catalog-api-...>` | Deployment одразу створює новий под (знову 2/2) |
| Readiness ≠ liveness | `kubectl scale deployment sqlserver --replicas=0` | поди catalog-api стають **0/1 NotReady** (readiness: БД недоступна) і виключаються з Service, але **не перезапускаються** (liveness перевіряє лише процес). `--replicas=1` → знову Ready |

Сценарії перевірено на тих самих образах і змінних оточення в Docker-мережі:
- Job `--migrate-only`: міграції + 12 готелів, вихід 0;
- `/health/live` 200, `/health/ready` 200;
- Gateway: без токена 401, з dev-токеном — список готелів;
- зупинка SQL Server: `live` 200, `ready` 503; після старту знову 200.

### `/health/live` і `/health/ready` в усіх середовищах

`MapDefaultEndpoints()` (ServiceDefaults, Лаб. 07) реєструє `/health`, `/health/live` (`/alive`) і `/health/ready` **без** перевірки `IsDevelopment()`, тож вони працюють і в контейнері з `ASPNETCORE_ENVIRONMENT=Production`. live містить лише перевірку процесу (тег `live`); ready — залежності (БД, Redis, RabbitMQ; тег `ready`).

## Скріншоти (`docs/screenshots/lab-10/`)

![docker images](docs/screenshots/lab-10/docker-images.png)

![kubectl get pods,svc](docs/screenshots/lab-10/pods-svc.png)

![/api/products через port-forward](docs/screenshots/lab-10/api-products.png)

![Самовідновлення після delete pod](docs/screenshots/lab-10/self-healing.png)

![NotReady при зупиненій БД](docs/screenshots/lab-10/not-ready.png)

![aspirate generate](docs/screenshots/lab-10/aspirate.png)

## Контрольні питання (коротко)

- **Багатоетапний Dockerfile.** SDK потрібен лише для збірки. Фінальний образ на aspnet-runtime менший і має меншу поверхню атаки. Окремий шар restore кешує NuGet-пакети.
- **Deployment vs Pod.** Под смертний. Deployment (через ReplicaSet) підтримує задану кількість реплік і перестворює поди після збою або видалення. Він же робить rolling update.
- **Service ClusterIP.** Стабільне DNS-ім'я і віртуальна IP для мінливого набору подів (вибір за label). Доступний лише всередині кластера; ззовні — port-forward / Ingress.
- **liveness vs readiness.** Liveness — «процес живий?»: збій → перезапуск. Readiness — «готовий приймати трафік?»: збій → под виключається з Service без перезапуску. Тому БД перевіряється лише в readiness: інакше збій бази перезапускав би всі поди.
- **ConfigMap vs Secret.** ConfigMap — відкриті налаштування. Secret — паролі й ключі: окремий RBAC, не потрапляють у репозиторій, створюються `kubectl create secret`.
- **Service discovery.** Aspire передавав `services__<name>__http__0`. У Kubernetes ту саму змінну задає ConfigMap з DNS-іменем Service, тому код Gateway не змінюється.
- **aspirate vs вручну.** aspirate швидко дає повну картину з AppHost. Ручні маніфести — для контролю: репліки, probes, ресурси, міграції окремим Job, секрети поза репозиторієм.
