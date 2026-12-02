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
| 09 | **Автентифікація й авторизація: ASP.NET Identity + JWT, Duende IdentityServer, Keycloak + Pulumi** | `lab-09` | цей файл (нижче) |

> З Лаб. 05 сервіси лежать у `src/Services/…`. Шляхи в документації попередніх лаб відповідають стану їхніх гілок.

---




# Лаб. 09 — Автентифікація та авторизація мікросервісів

**Практичне заняття № 09.** Три підходи до безпеки платформи StayHub, реалізовані разом:

| Частина | Identity Provider | Що видає | Як перевіряє сервіс |
|---|---|---|---|
| 1 | **Auth Service** (`src/StayHub.AuthService`): ASP.NET Core Identity + JWT | access 15 хв (HS256) + refresh 7 днів у HttpOnly cookie | секрет `Jwt:SecretKey`, issuer `stayhub-auth`, audience `stayhub-api`; ролі `User` / `Admin` |
| 2 | **Duende IdentityServer** (`src/StayHub.IdentityServer`), OAuth 2.0 / OIDC | Authorization Code (postman, swagger + PKCE), Client Credentials (aggregator) | `Authority` (ключі з discovery), `Audience` = ApiResource, scopes |
| 3 | **Keycloak** (Aspire, volume) + **Pulumi** (`infra/keycloak`) | токен із `authorization.permissions` | `AddKeycloakJwtBearer`, `[RequirePermission]` |

Кожен ресурсний сервер приймає токени всіх трьох видавців. Схема за замовчуванням (`PolicyScheme`) обирає обробник за claim `iss`.
Код спільний: бібліотека **`src/StayHub.Security`**:
- `PlatformAuthentication` — три JwtBearer-схеми;
- `Permissions`, `Scopes` — матриця ролей;
- `[RequirePermission]`, `PermissionRequirement`, `PermissionAuthorizationHandler`, `PermissionPolicyProvider`;
- Swagger: Bearer і OAuth2 PKCE.

```
Клієнт ──JWT──► Gateway :5000 (валідує JWT ДО проксіювання; /auth/** — anonymous; X-User-Id із claims)
                  ├─ /auth/**, /users/**   → auth-service   (IdentityDb)
                  ├─ /api/bookings, guests, rooms → bookings-api  (orders-api)
                  ├─ /api/hotels, room-types, amenities → catalog-api (products-api)
                  ├─ /api/reviews, …       → reviews-api
                  ├─ /api/payments/**      → payments-api (заглушка, лише admin)
                  └─ /api/aggregator/**    → aggregator ──gRPC + токен Client Credentials──► сервіси
identityserver :5400 (IdentityServerDb, окремий SQL Server)      keycloak :8080 (volume, realm DevRealmDrivers ← Pulumi)
```

## 0. Запуск

```bash
dotnet run --project src/StayHub.AppHost
```

Секрети — **параметри AppHost** (`secret: true`). Вони генеруються під час першого запуску й зберігаються в user secrets AppHost. Значення видно в Dashboard → **Parameters**. У репозиторії секретів немає.

| Параметр | Для чого |
|---|---|
| `jwt-secret` | ключ підпису JWT Auth Service (Auth Service, Gateway, усі сервіси) |
| `dev-password` | пароль `admin` / `admin@stayhub.local` (Auth Service) і демо-користувачів `alice` (Admin) / `bob` (User) в IdentityServer |
| `postman-client-secret`, `aggregator-client-secret` | секрети клієнтів IdentityServer |
| `keycloak-admin-password` | адміністратор Keycloak (`admin`), Admin Console http://localhost:8080 |

Нові ресурси AppHost:
- база `IdentityDb` (на SQL Server `sql`);
- окремий SQL Server `identityserver-sql` з базою `IdentityServerDb`;
- `keycloak` (`AddKeycloak(..., 8080).WithDataVolume()`);
- проєкти `auth-service`, `identityserver` (порт 5400), `payments-api`.

Міграції застосовуються під час старту:
- Auth Service — `InitialIdentity`;
- IdentityServer — `InitialPersistedGrant`, `InitialConfiguration`, `InitialApplication`.

## 1. Auth Service — ASP.NET Identity + JWT

- **Identity**:
  - `ApplicationUser : IdentityUser` (профіль, `CreatedAt`);
  - `ApplicationDbContext : IdentityDbContext` з таблицями AspNet* і власною `RefreshTokens`.
- **Паролі та lockout**:
  - пароль ≥ 8 символів, з цифрою, великою та малою літерою й спецсимволом;
  - 5 невдалих спроб → блокування на 15 хв (`423 Locked`);
  - `RequireConfirmedEmail`.
- **Access token (15 хв)**:
  - claims: `sub`, `username`, `email`, `role` (кілька), `jti`;
  - повертається в тілі відповіді.
- **Refresh token (7 днів)**:
  - криптографічно випадковий; у БД зберігається лише SHA-256 хеш, дати створення / закінчення, IP і відкликання;
  - передається в cookie `stayhub_refresh`: `HttpOnly`, `SameSite=Strict`, `Path=/auth`.
- **Rotation**:
  - кожен refresh одноразовий: старий відкликається з `ReplacedBy`;
  - повторне використання відкликаного токена (можлива крадіжка) відкликає **всі** сесії користувача.
- **Email і пароль**:
  - mock email service: лист пишеться в лог і в `GET /dev/emails` (лише Development);
  - токени підтвердження email і скидання пароля мають термін дії 3 год;
  - токен скидання одноразовий: після `ResetPasswordAsync` змінюється security stamp;
  - після reset / change password усі refresh tokens відкликаються.
- **Ролі**:
  - ролі `User` і `Admin` створюються під час старту, адміністратор — з параметра;
  - admin-endpoints мають `[Authorize(Roles = "Admin")]`;
  - owner-endpoints порівнюють `sub` з `{id}` (або користувач — Admin).

| Endpoint | Метод | Доступ |
|---|---|---|
| `/auth/register` | POST | Anonymous → роль User + лист |
| `/auth/login` | POST | Anonymous (403, доки email не підтверджено) |
| `/auth/refresh-token` | POST | Anonymous (cookie або тіло) |
| `/auth/revoke-token`, `/auth/logout`, `/auth/change-password`, `/auth/me` | POST/GET | Authenticated |
| `/auth/verify-email`, `/auth/resend-verification`, `/auth/forgot-password`, `/auth/reset-password` | POST | Anonymous |
| `/users` | GET | Admin |
| `/users/{id}` | GET, PUT | Owner або Admin |
| `/users/{id}` | DELETE | Admin |
| `/users/{id}/refresh-tokens` | GET | Owner або Admin |
| `/users/{id}/roles` | GET | Authenticated |
| `/users/{id}/roles`, `/users/{id}/roles/{role}` | POST, DELETE | Admin |

**Gateway** (`StayHub.ApiGateway`):
- маршрути `/auth/**` (`AuthorizationPolicy: anonymous`) і `/users/**`, `/api/**` (`default` — потрібен валідний JWT, інакше 401 ще до проксіювання);
- заголовок `Authorization` пересилається без змін;
- transform додає `X-User-Id` / `X-User-Name` з claims; підроблені клієнтом значення видаляються.

**Мікросервіси**:
- `AddPlatformAuthentication(ResourceServer.X)` + `[Authorize]` / `[RequirePermission]` на кожному endpoint;
- токен валідується локально, без звернення до Auth Service.

**Claims у бізнес-логіці**:
- bookings-api: `ICurrentUser` у BLL;
  - користувач без `orders:approve` бачить і змінює лише **власні** бронювання (гість з email із токена), чуже → 403;
  - `ChangedBy` / `UpdatedBy` в історії — username із токена;
- reviews-api: автор відгуку = користувач із токена.

## 2. Duende IdentityServer

- `AddIdentityServer().AddAspNetIdentity<ApplicationUser>().AddConfigurationStore(...).AddOperationalStore(...)`:
  - окрема база **IdentityServerDb** на окремому SQL Server;
  - міграції трьох контекстів у `Data/Migrations/{PersistedGrantDb, ConfigurationDb, ApplicationDb}`.
- **Quickstart UI** (Razor Pages: Login, Logout, Consent, Grants, Diagnostics, ...) — з офіційного шаблону Duende.
- `Config.cs` → ConfigurationDb під час старту:
  - IdentityResources `openid`, `profile`, `roles`;
  - ApiScopes `orders.read/write`, `products.read/write`, `reviews.read/write`, `payments.read/write`;
  - ApiResources `orders_api`, `products_api`, `reviews_api`, `payments_api` (audience сервісів).

| Client | Flow | Деталі |
|---|---|---|
| `postman` | Authorization Code | confidential (секрет), redirect `https://oauth.pstmn.io/v1/callback`, `offline_access` |
| `aggregator_service` | Client Credentials | лише `orders.read products.read reviews.read`; у токені **немає `sub`** |
| `swagger` | Authorization Code + **PKCE** | public, без секрету; redirect — `/swagger/oauth2-redirect.html` кожного сервісу. У Swagger UI кожного сервісу: Authorize → IdentityServer |

**Сервіси**:
- схема `IdentityServer`: `Authority = http://localhost:5400`, `Audience` = ApiResource, тип токена `at+jwt`;
- scope → permissions (`orders.read` → `orders:read`, `orders.write` → create / update / delete / approve);
- токен з API-scopes обмежений саме ними, навіть для ролі Admin.

**Aggregator**:
- `ClientCredentialsTokenProvider` отримує токен через `POST /connect/token` і кешує його до закінчення строку дії;
- `ServiceAuthorizationHandler` додає токен до кожного gRPC-виклику, на кожну спробу Polly;
- без IdentityServer пересилає токен користувача.

## 3. Keycloak + Pulumi

Keycloak розгортається за траєкторією Б: `AddKeycloak` + volume; у сервісах — `AddKeycloakJwtBearer` через service discovery. Realm описує Pulumi-проєкт **`infra/keycloak`** (C#, `Pulumi.Keycloak`):

- **Realm `DevRealmDrivers`**: `RegistrationAllowed`, `ResetPasswordAllowed`, `RememberMe`, themes, access token 15 хв, password policy.
- **Resource Servers** (`orders-api`, `products-api`, `payments-api`, а також `reviews-api`):
  - confidential client з Authorization (`ENFORCING`, `AFFIRMATIVE`);
  - authorization scopes = permissions (таблиця 6) і resource;
  - client-ролі з тими самими назвами.
- **Ролі** `admin` / `manager` / `user` / `guest` — **composite** з client-ролей за матрицею (таблиця 7). Payments видає permissions лише `admin`.
- **Permission Policies**: на кожну пару «роль × resource server» — `ClientRolePolicy` + scope-based `ClientAuthorizationPermission`.
- **Client scope `stayhub-permissions`**:
  - audience mappers усіх resource servers;
  - protocol mapper `authorization.permissions.<client>` (client-ролі → claim).
- **Clients** — `ClientFactory`; default scopes і mappers — extension methods `WithDefaultScopes` / `WithAudience` / `WithPermissions`:
  - `orders.postman` (Authorization Code);
  - `orders.swagger` (public + PKCE);
  - `aggregator` (Client Credentials, service account лише з `*:read`);
  - `stayhub.dev-cli` (password grant лише для скрипту перевірки матриці).
- **Users**: `alice.admin`, `john.manager`, `bob.user`, `gina.guest`. Email підтверджено, пароль тимчасовий (`stayhub:temporaryPasswords`), ролі — через `UserRoles`.
- **Outputs**: `RealmUrl`, `AdminConsoleUrl`, `TokenEndpoint`, `ClientIds`, `ClientSecrets` (secret), `ResourceServers`, `Users`.

```bash
cd infra/keycloak
pulumi login --local                                   # або Pulumi Cloud
pulumi stack select dev || pulumi stack init dev
pulumi config set --secret keycloak:password <keycloak-admin-password з Dashboard>
pulumi config set --secret stayhub:testUserPassword <пароль тестових користувачів>
pulumi preview        # 98 ресурсів: realm, 8 clients, ролі, scopes, policies, permissions, mappers, users
pulumi up
pulumi stack output   # ClientSecrets: pulumi stack output ClientSecrets --show-secrets
pulumi destroy        # прибрати після демонстрації
```

Для автоматичної перевірки матриці: `pulumi config set stayhub:temporaryPasswords false`. Тимчасовий пароль вимагає зміни під час першого входу, тому password grant із ним не працює.

**`[RequirePermission("orders:create")]`** стоїть на **кожному** endpoint сервісів. Це також gRPC-сервіси (Aggregator має `*:read`).
- `PermissionPolicyProvider` створює політику `perm:<permission>` на льоту.
- `PermissionAuthorizationHandler` читає `authorization.permissions` у форматі mapper `{ "orders-api": [...] }` і RPT `[{ rsname, scopes }]`.
- Також підтримуються scopes IdentityServer і ролі Auth Service за тією самою матрицею.
- Відмова — **403**, а не 500.

### Матриця: фактичні коди через Gateway з токенами Keycloak

`KC_PASSWORD=... ./scripts/keycloak-matrix.sh`. 403 — permission відсутній. 2xx / 400 / 404 / 409 — доступ є, далі працює бізнес-валідація (неіснуючий id, невалідне тіло).

| Endpoint (StayHub) | Permission | admin | manager | user | guest |
|---|---|---|---|---|---|
| `GET /api/bookings` (GET /orders) | orders:read | 200 | 200 | 200 | **403** |
| `POST /api/bookings` | orders:create | 201 | **403** | 201 | **403** |
| `PUT /api/bookings/{id}` | orders:update | 200 | **200** | **403** | **403** |
| `DELETE /api/bookings/{id}` | orders:delete | 404 | **403** | **403** | **403** |
| `POST /api/bookings/{id}/confirm` (approve) | orders:approve | 204 | 204 | **403** | **403** |
| `GET /api/hotels` (GET /products) | products:read | 200 | 200 | 200 | 200 |
| `POST /api/hotels` | products:create | 400 | **403** | **403** | **403** |
| `PUT /api/hotels/{id}` | products:update | 400 | 400 | **403** | **403** |
| `DELETE /api/hotels/{id}` | products:delete | 404 | **403** | **403** | **403** |
| `POST /api/hotels/{id}/publish` | products:publish | 404 | 404 | **403** | **403** |
| `GET /api/payments` | payments:read | 200 | **403** | **403** | **403** |
| `POST /api/payments/process` | payments:process | 201 | **403** | **403** | **403** |
| `POST /api/payments/refund` | payments:refund | 404 | **403** | **403** | **403** |

Контрольна точка: manager отримує **200** на PUT і **403** на DELETE, user — 403 на будь-якому endpoint payments-api.

## 4. Декодовані JWT

Auth Service (`POST /auth/login`), ролі в токені:
```json
{ "sub": "8ffaa64a-…", "username": "admin", "email": "admin@stayhub.local", "email_verified": true,
  "role": ["User", "Admin"], "iss": "stayhub-auth", "aud": "stayhub-api", "exp": … }   // exp - iat = 900 с
```
IdentityServer, Client Credentials (`aggregator_service`): **без `sub`**, лише ідентичність сервісу:
```json
{ "iss": "http://localhost:5400", "aud": ["orders_api", "products_api", "reviews_api"], "client_id": "aggregator_service",
  "scope": ["orders.read", "products.read", "reviews.read"] }
```
Keycloak, `john.manager`:
```json
{ "iss": "http://localhost:8080/realms/DevRealmDrivers", "aud": ["products-api", "payments-api", "reviews-api", "orders-api", "account"],
  "preferred_username": "john.manager", "realm_access": { "roles": ["manager", …] },
  "authorization": { "permissions": {
      "orders-api":   ["orders:read", "orders:update", "orders:approve"],
      "products-api": ["products:read", "products:update", "products:publish"],
      "reviews-api":  ["reviews:read", "reviews:write", "reviews:moderate"] } } }
```

## 5. Postman і тести

**Postman** — [`docs/lab-09/StayHub-Lab09.postman_collection.json`](docs/lab-09/StayHub-Lab09.postman_collection.json):
- Ч. 1: register → mock email → verify → login → refresh → revoke → logout → reset / change password → users / roles;
- Ч. 2: Authorization Code (postman), Client Credentials, swagger без PKCE;
- Ч. 3: токени 4 ролей, Authorization Code (`orders.postman`), матриця для кожної ролі.

Секрети вставляються у змінні колекції з Dashboard / `pulumi stack output`.

**Тести** (`dotnet test`, нове — `tests/StayHub.Auth.Tests`):
- `AuthServiceTests` (Identity на InMemory, справжні JWT і cookies):
  - роль User під час реєстрації;
  - login блокується до підтвердження email;
  - access 15 хв із `sub`/`username`/`role`;
  - cookie HttpOnly + Path=/auth + 7 днів;
  - rotation і виявлення повторного використання;
  - logout, revoke;
  - одноразовий reset-токен із відкликанням refresh;
  - change-password, lockout;
  - `/users`: 401 / 403 / owner / Admin;
  - чужий ключ і прострочений токен → 401.
- `IdentityServerTests` (EF-сховища на InMemory):
  - clients / scopes / resources;
  - discovery;
  - Client Credentials без `sub` зі scopes і audience;
  - неправильний секрет або недозволений scope → 400;
  - public client без PKCE → помилка, з PKCE → сторінка логіну.
- `PermissionTests`:
  - матриця payments-api для 4 ролей;
  - 401 без токена;
  - формати Keycloak (mapper і RPT);
  - scopes IdentityServer, обмеження токена його scopes;
  - матриця ролей.
- Сервіси та платформа:
  - `Bookings.Tests/ApiTests`: матриця orders (manager PUT 200 / DELETE 403 ...), 401;
  - `CurrentUserTests`: власні бронювання, 403 на чуже, аудит `UpdatedBy`, конкурентність;
  - `Catalog.Tests/GrpcTests`: gRPC без permission → `PermissionDenied`, без токена → `Unauthenticated`;
  - `Platform.Tests/GatewayTests`: 401 до проксіювання, підроблений / прострочений токен, `/auth` anonymous, `Authorization` пересилається, `X-User-Id` з токена, а не від клієнта.

Тести попередніх лаб працюють з тестовим JWT Admin (`tests/Shared/TestTokens.cs`).

**Скріншоти** (`docs/screenshots/lab-09/`):

![Aspire Dashboard: auth-service, identityserver, keycloak, payments-api](docs/screenshots/lab-09/resources.png)

![Login: access token + HttpOnly cookie](docs/screenshots/lab-09/login-cookie.png)

![Gateway: 401 без токена, 403 User на /users](docs/screenshots/lab-09/401-403.png)

![IdentityServer: сторінка логіну Quickstart UI](docs/screenshots/lab-09/identityserver-login.png)

![Keycloak Admin Console: realm DevRealmDrivers](docs/screenshots/lab-09/keycloak-realm.png)

![pulumi up](docs/screenshots/lab-09/pulumi-up.png)

![Матриця ролей (scripts/keycloak-matrix.sh)](docs/screenshots/lab-09/matrix.png)

## 6. Контрольні питання (коротко)

- **Access + refresh.** Короткий access token (15 хв) обмежує шкоду від крадіжки. Довгий refresh дає змогу не логінитися знову. Refresh лежить у HttpOnly cookie: JavaScript його не бачить, тож XSS не вкраде.
- **Rotation.** Кожен refresh одноразовий. Повторне використання старого — ознака крадіжки, тому відкликаються всі сесії.
- **Локальна валідація.** Сервіс перевіряє підпис, issuer, audience і строк дії сам. Auth Service / IdP — не точка відмови для кожного запиту. Ціна: відкликаний access token живе до кінця свого строку, тому він короткий.
- **Authorization Code vs Client Credentials.** Перший — від імені людини через браузер і login page. Другий — сервіс від власного імені, без `sub`.
- **PKCE.** Public client не має секрету. `code_verifier` / `code_challenge` не дає використати перехоплений code.
- **Ролі vs permissions.** Ролі централізовані в IdP. Permissions — конкретні дії на конкретному ресурсі. Рішення приймає сервіс локально через `[RequirePermission]`.
- **Payments лише admin.** Найчутливіший ресурс: найменші привілеї, явна відмова (403) для всіх інших ролей.
- **Infrastructure as Code.** Realm, clients, ролі й користувачі відтворюються однією командою `pulumi up`. Зміни видно в `pulumi preview` і рев'ю, без ручного клікання в консолі.
