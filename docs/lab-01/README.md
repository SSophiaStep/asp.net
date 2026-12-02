# StayHub — система бронювання готелів

**Практичне заняття № 01.** ASP.NET. Проєктування та розробка баз даних для мікросервісної архітектури.

> **Гілка:** `lab-01`. Це три самостійні бази даних, по одній на кожен обмежений контекст. Їх можна розгорнути з нуля скриптами з цього репозиторію.

## Зміст

1. [Предметна область і межі контекстів](#1-предметна-область-і-межі-контекстів)
2. [Агрегати та таблиця політики дублювання](#2-агрегати-та-таблиця-політики-дублювання)
3. [Технології персистентності](#3-технології-персистентності)
4. [Структура репозиторію](#4-структура-репозиторію)
5. [Розгортання з нуля](#5-розгортання-з-нуля)
6. [Проєкт №1: StayHub_Booking (SQL Server + ADO.NET/Dapper)](#6-проєкт-1--stayhub_booking-sql-server--adonetdapper)
7. [Проєкт №2: StayHub_Catalog (SQL Server + EF Core)](#7-проєкт-2--stayhub_catalog-sql-server--ef-core)
8. [Проєкт №3: StayHub_Reviews (MongoDB)](#8-проєкт-3--stayhub_reviews-mongodb)
9. [Аудит, м'яке видалення, конкурентність, безпека](#9-аудит-мяке-видалення-конкурентність-безпека)
10. [Самоперевірка за критеріями приймання](#10-самоперевірка-за-критеріями-приймання)

---

## 1. Предметна область і межі контекстів

**Опис домену.** StayHub — онлайн-сервіс бронювання готелів. **Гості** шукають готелі й номери, бронюють їх на певні дати, оплачують і залишають відгуки. **Адміністратори готелів** ведуть каталог: готелі, типи номерів, ціни, зручності. Система потрібна, щоб гість міг швидко знайти й гарантовано забронювати вільний номер, а готель отримував завантаження й зворотний зв'язок.

Систему розбито на **3 обмежені контексти** (Bounded Context). Кожен має **власну БД**. Між базами немає жодних JOIN і жодного FOREIGN KEY. Інші сервіси знають чужу сутність лише за ідентифікатором.

| # | Контекст (сервіс) | БД | Сутності, якими володіє контекст | Чужі сутності (лише Id і копія/знімок) |
|---|---|---|---|---|
| 1 | **Бронювання** (Booking) | `StayHub_Booking`, SQL Server | Guest, Booking, BookingDetails, BookingRoom, BookingStatusHistory, Payment | Room (локальна копія довідника Каталогу) |
| 2 | **Каталог** (Catalog) | `StayHub_Catalog`, SQL Server | Hotel, HotelDetail, RoomType, Room, Amenity, RoomTypeAmenity | рейтинг готелю (копія з Reviews) |
| 3 | **Відгуки та обговорення** (Reviews) | `StayHub_Reviews`, MongoDB | Review (+ вбудовані Comment), Discussion, Message, HotelRating (read model) | hotelName (Каталог), author.displayName (Booking) |

```
 ┌──────────────────────┐   RoomUpdated / HotelRenamed    ┌──────────────────────┐
 │  Catalog (EF Core)   │ ──────────────────────────────▶ │  Booking (Dapper)    │
 │  StayHub_Catalog     │                                 │  StayHub_Booking     │
 └──────────────────────┘                                 └──────────────────────┘
        ▲      │ HotelRenamed                                      │ BookingCheckedOut,
        │      ▼                                                   │ GuestUpdated
        │  ┌──────────────────────┐                                ▼
        └──│  Reviews (MongoDB)   │ ◀──────────────────────────────┘
 HotelRating│  StayHub_Reviews     │
 Recalculated└──────────────────────┘
          (пунктир = асинхронні події; FOREIGN KEY між базами немає)
```

## 2. Агрегати та таблиця політики дублювання

### Агрегати і життєвий цикл

| Контекст | Агрегат (корінь → складові) | Життєвий цикл |
|---|---|---|
| Booking | **Booking** → BookingDetails (1:1), BookingRooms (1:N), BookingStatusHistory (1:N) | `Pending → Confirmed → Paid → CheckedIn → CheckedOut`; `Cancelled` можливий лише до оплати. Складові змінюються тільки через процедури агрегату. |
| Booking | **Guest** | Створюється при першому бронюванні (find-or-create за Email), далі лише оновлюється. Видаляється м'яко. |
| Booking | **Payment** | Створюється лише для `Confirmed` бронювання і ніколи не видаляється (фінансовий запис). |
| Catalog | **Hotel** → HotelDetail (1:1), RoomTypes (1:N) → Rooms (1:N), RoomTypeAmenities (M:N) | Готель публікує адміністратор. Ціни й номери змінюються, кожна зміна генерує подію для інших сервісів. |
| Catalog | **Amenity** (довідник) | Довідник, змінюється рідко. |
| Reviews | **Review** → author, stay, subRatings, comments (вбудовані) | `pending → published / hidden`. Коментарі живуть усередині відгуку. |
| Reviews | **Discussion** → lastMessages (вбудоване прев'ю); **Message** — окремі документи | Гілка `open → closed`, повідомлень може бути необмежено багато. |
| Reviews | **HotelRating** (read model) | Перераховується aggregation pipeline (`$merge`) після змін відгуків. |

### Таблиця політики дублювання даних

| Поле | Де зберігається | Джерело (власник даних) | Політика узгодженості |
|---|---|---|---|
| `BookingRooms.HotelName`, `RoomNumber`, `RoomTypeName`, `PricePerNight` | БД Бронювань | `Hotels` / `RoomTypes` / `Rooms` (БД Каталогу) | **Знімок** на момент бронювання. **Не оновлюється** (як `OrderItem.ProductName/UnitPrice` в eShop): гість платить ту ціну, яку бачив. |
| `Rooms.HotelId`, `HotelName`, `RoomNumber`, `RoomTypeName`, `Capacity`, `PricePerNight`, `IsActive` (локальна копія довідника) | БД Бронювань | `Rooms` + `RoomTypes` + `Hotels` (БД Каталогу) | **Копія для читання.** Оновлюється подіями `RoomCreated`, `RoomUpdated`, `RoomPriceChanged`, `HotelRenamed`, `RoomDeactivated` з Каталогу (eventual consistency, Лаб. 08). Редагувати можна лише в Каталозі. |
| `reviews.hotelName`, `reviews.roomTypeName`, `discussions.hotelName`, `hotelRatings.hotelName` | БД Відгуків (MongoDB) | `Hotels.Name`, `RoomTypes.Name` (БД Каталогу) | **Копія для читання.** Оновлюється подією `HotelRenamed` / `RoomTypeRenamed` (`updateMany({hotelId}, {$set: {hotelName}})`). |
| `reviews.author.displayName`, `discussions.createdBy.displayName`, `messages.author.displayName` | БД Відгуків (MongoDB) | `Guests.FullName` (БД Бронювань) | **Копія для читання.** Оновлюється подією `GuestUpdated` (індекс `ix_reviews_author`). |
| `reviews.bookingId`, `reviews.stay.checkIn/checkOut/nights` | БД Відгуків (MongoDB) | `Bookings` (БД Бронювань) | **Знімок** з події `BookingCheckedOut`, тобто підтвердження реального проживання. **Не оновлюється.** |
| `Hotels.AverageRating`, `Hotels.ReviewsCount` | БД Каталогу | `hotelRatings` (БД Відгуків) | **Копія для читання.** Оновлюється подією `HotelRatingRecalculated` після перерахунку `$merge`. Редагує лише Reviews. |

**Правило:** у кожного дубльованого поля рівно **один власник**, і тільки він його редагує. Dual write заборонено. FOREIGN KEY на іншу базу не створюється в жодному з цих випадків.

## 3. Технології персистентності

| Проєкт | Контекст | Технологія | Чому |
|---|---|---|---|
| №1 | Бронювання | SQL Server + **ADO.NET & Dapper** (Лаб. 02) | Транзакційний процес: перевірка доступності номерів без подвійного бронювання, переходи статусів, оплата. Потрібні збережувані процедури, явні транзакції й блокування. |
| №2 | Каталог | SQL Server + **EF Core Code First** (Лаб. 03) | Багато пов'язаних сутностей і всі типи зв'язків (1:1, 1:N, M:N з власними полями). Зручно показати Fluent API, seed-дані (HasData) і міграції. |
| №3 | Відгуки | **MongoDB** (Лаб. 04) | Структура відгуків різна: є підоцінки, фото, теги, модерація, вкладені коментарі. Обговорення бувають довгими. Тому підходять документи з піддокументами й гнучкою схемою. |

## 4. Структура репозиторію

```
.
├── docker-compose.yml               # SQL Server 2022 + MongoDB 7
├── scripts/
│   ├── deploy.ps1                   # розгортання всіх 3 баз (Windows)
│   └── deploy.sh                    # те саме для bash
├── Project1.Booking.Db/             # Проєкт №1 — StayHub_Booking
│   ├── 00_create_database.sql
│   ├── schema.sql                   # DDL: 7 таблиць, PK/FK/UNIQUE/CHECK/DEFAULT, індекси, view
│   ├── procedures.sql               # 6 збережуваних процедур
│   ├── seed.sql                     # ідемпотентні тестові дані
│   ├── security.sql                 # логін застосунку (least privilege), SQLCMD mode
│   └── tests.sql                    # перевірки: CRUD, пошук, пагінація, транзакції
├── Project2.Catalog.Db/             # Проєкт №2 — StayHub_Catalog
│   ├── 00_create_database.sql
│   ├── schema.sql                   # V001 InitialCreate: 6 сутностей
│   ├── seed.sql                     # довідникові дані (MERGE)
│   ├── tests.sql
│   └── migrations/V002__add_hotel_website.sql
├── Project3.Reviews.Mongo/          # Проєкт №3 — StayHub_Reviews
│   ├── init.js                      # колекції + $jsonSchema + індекси
│   ├── seed.js                      # ідемпотентні документи (upsert за _id)
│   ├── queries.js                   # CRUD, пошук, пагінація, $lookup, aggregation
│   └── samples/*.json               # приклади документів (Extended JSON)
└── docs/erd/                        # ERD (PNG + Graphviz-джерела .dot)
```

## 5. Розгортання з нуля

### Вимоги

- **Docker Desktop.** Або встановлені локально SQL Server 2019+ (Developer/Express) і MongoDB 6+ з `mongosh`.
- Порти `1433` і `27017` мають бути вільні.

### Варіант А: Docker (рекомендовано)

```powershell
git clone https://github.com/SSophiaStep/asp.net.git
cd asp.net
git checkout lab-01

docker compose up -d                 # 1) підняти SQL Server і MongoDB
docker compose ps                    #    дочекатися статусу (healthy), ~30 с
.\scripts\deploy.ps1                 # 2) створити 3 БД: схема → процедури → seed
.\scripts\deploy.ps1 -RunTests       # 3) (необов'язково) прогнати перевірочні запити
```

У Linux/macOS/Git Bash замість `deploy.ps1` використовуйте `./scripts/deploy.sh` або `./scripts/deploy.sh --tests`.

Пароль SA за замовчуванням: `StayHub_Dev_Passw0rd!`. Його можна змінити змінною середовища `MSSQL_SA_PASSWORD` перед `docker compose up`.

### Варіант Б: вручну (SSMS / Azure Data Studio / mongosh)

Виконуйте файли **строго в такому порядку**:

| Крок | БД | Файл | Що робить |
|---|---|---|---|
| 1 | Booking | `Project1.Booking.Db/00_create_database.sql` | створює `StayHub_Booking` |
| 2 | Booking | `Project1.Booking.Db/schema.sql` | таблиці, ключі, обмеження, індекси, `vw_BookingSummary` |
| 3 | Booking | `Project1.Booking.Db/procedures.sql` | 6 процедур |
| 4 | Booking | `Project1.Booking.Db/seed.sql` | номери-копії, 4 гості, 5 бронювань у різних статусах |
| 5 | Booking | `Project1.Booking.Db/security.sql` *(необов'язково, SQLCMD mode)* | логін `stayhub_booking_app` з доступом лише до своєї БД |
| 6 | Catalog | `Project2.Catalog.Db/00_create_database.sql` | створює `StayHub_Catalog` |
| 7 | Catalog | `Project2.Catalog.Db/schema.sql` | 6 таблиць, індекси, `vw_HotelCatalog`, журнал `SchemaVersions` |
| 8 | Catalog | `Project2.Catalog.Db/seed.sql` | 3 готелі, 5 типів номерів, 7 номерів, 8 зручностей |
| 9 | Catalog | `Project2.Catalog.Db/migrations/V002__add_hotel_website.sql` *(необов'язково)* | приклад міграції |
| 10 | Reviews | `mongosh "mongodb://localhost:27017" Project3.Reviews.Mongo/init.js` | 4 колекції з валідаторами та індексами |
| 11 | Reviews | `mongosh "mongodb://localhost:27017" Project3.Reviews.Mongo/seed.js` | 5 відгуків, 2 обговорення, 5 повідомлень, рейтинги |
| 12 | усі | `tests.sql` ×2, `queries.js` | перевірка |

Усі скрипти **ідемпотентні**: `IF OBJECT_ID … IS NULL`, `IF NOT EXISTS`, `CREATE OR ALTER`, `MERGE`, а в MongoDB `replaceOne(..., {upsert: true})` і `collMod`. Повторний запуск не створює дублікатів і не дає помилок.

**Важливо:** спершу розгорніть Проєкт №1 на чистій базі. Тоді бронювання отримають `Id = 1…5`, і з ними збігатиметься `reviews.bookingId = 5` (BK-SEED-0005) у MongoDB.

### Як перевірити процедури, індекси й обмеження

```sql
USE StayHub_Booking;
EXEC dbo.usp_Booking_GetById @BookingId = 1;                         -- агрегат: 4 набори результатів
EXEC dbo.usp_Booking_ChangeStatus @BookingId = 3, @NewStatus = N'CheckedIn';
-- Msg 50003: Invalid status transition: Confirmed -> CheckedIn   (статус не змінився)
SELECT * FROM sys.foreign_keys;                                       -- лише внутрішні FK
SELECT name, filter_definition FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.Bookings');
```

```js
// mongosh
use StayHub_Reviews
db.reviews.find()                 // документи з різними наборами полів
db.reviews.getIndexes()
```

## 6. Проєкт №1: StayHub_Booking (SQL Server + ADO.NET/Dapper)

![ERD StayHub_Booking](../erd/booking-erd.png)

### Таблиці та зв'язки

| Таблиця | Призначення | Зв'язок |
|---|---|---|
| `Guests` | гість (аналог `Buyer` в eShop) | **1:N** → `Bookings` (`FK_Bookings_Guests`, `NO ACTION`: гостя з історією не видаляємо) |
| `Bookings` | корінь агрегату (аналог `Order`) | — |
| `BookingDetails` | деталі бронювання | **1:1**: `BookingId` одночасно PK і FK, `ON DELETE CASCADE` |
| `Rooms` | **локальна копія** номерів з Каталогу, `Id` = `Catalog.Rooms.Id` | FK на Каталог **немає**: `HotelId` — звичайний стовпець |
| `BookingRooms` | **M:N** `Bookings ↔ Rooms` (аналог `OrderItem`) | PK `(BookingId, RoomId)`, 2 FK і власні поля: знімок ціни/назви, `Nights`, `Discount`, обчислюваний `LineTotal` |
| `BookingStatusHistory` | журнал переходів статусів | 1:N від `Bookings`, `CASCADE` |
| `Payments` | платежі | 1:N від `Bookings`, `NO ACTION` (фінансові записи не видаляються каскадом) |

### Збережувані процедури (`procedures.sql`)

| # | Процедура | Тип | Опис |
|---|---|---|---|
| 1 | `usp_Guest_Upsert` | CRUD (C/U) | find-or-create гостя за Email у транзакції з `UPDLOCK, HOLDLOCK` |
| 2 | `usp_Booking_Create` | бізнес-операція, транзакція | перевіряє гостя, дати, активність і місткість номерів, **доступність** (без перетину дат, `UPDLOCK, HOLDLOCK`). Робить знімок ціни/назви в `BookingRooms`, рахує `TotalAmount`, пише історію |
| 3 | `usp_Booking_GetById` | CRUD (R) | повертає агрегат 4 наборами результатів (для Dapper `QueryMultiple`) |
| 4 | `usp_Booking_ChangeStatus` | **транзакційна зміна статусу** | явна транзакція, `SET XACT_ABORT ON`, `UPDLOCK`; перевіряє допустимий перехід; для `Paid` вимагає повної оплати; оптимістична конкурентність через `@ExpectedRowVersion` |
| 5 | `usp_Payment_Add` | бізнес-операція, транзакція | платіж лише для `Confirmed`, не більше за борг, ідемпотентність за `ExternalTransactionId`; після повної оплати бронювання **автоматично** стає `Paid` |
| 6 | `usp_Booking_SoftDelete` | CRUD (D) | м'яке видалення, лише для `Cancelled` / `CheckedOut` |

**Допустимі переходи статусів** (за зразком `OrderStatus` з eShop):

```
Pending ──▶ Confirmed ──▶ Paid ──▶ CheckedIn ──▶ CheckedOut
   │            │
   └────────────┴──▶ Cancelled      (скасування лише ДО оплати)
```

Недопустимий перехід (наприклад, заселити неоплачене бронювання `Confirmed → CheckedIn` чи скасувати оплачене `Paid → Cancelled`) завершується **керованою помилкою** `THROW 50003`. Транзакція відкочується, дані не змінюються. Коди всіх помилок (50001–50014) перелічено в заголовку `procedures.sql`.

### Індекси і запити, під які їх створено

| Індекс | Запит |
|---|---|
| `IX_Bookings_GuestId_Status` (покриваючий, фільтр `IsDeleted = 0`) | «бронювання гостя з певним статусом» (кабінет гостя) |
| `IX_Bookings_CheckInDate` (покриваючий, фільтрований) | «заїзди на дату/період» (рецепція), keyset-пагінація |
| `IX_BookingRooms_RoomId` | перевірка доступності номера в `usp_Booking_Create` (PK починається з `BookingId` і для цього не підходить) |
| `IX_BookingStatusHistory_BookingId` | історія статусів бронювання за часом |
| `IX_Payments_BookingId` (INCLUDE `Amount`) | сума сплаченого за бронювання |
| `UX_Payments_ExternalTransactionId` (UNIQUE, фільтр `IS NOT NULL`) | захист від повторної обробки колбека платіжного шлюзу |
| `IX_Rooms_HotelId_Active` (фільтр `IsActive = 1`) | номери готелю для вибору; обробка події `HotelRenamed` |

## 7. Проєкт №2: StayHub_Catalog (SQL Server + EF Core)

![ERD StayHub_Catalog](../erd/catalog-erd.png)

| Сутність | Зв'язок | Ключові обмеження |
|---|---|---|
| `Hotels` | — | `UNIQUE(Slug)`, `CHECK StarRating 1..5`, `CHECK AverageRating 1..5` |
| `HotelDetails` | **1:1** з `Hotels` (PK = FK, `CASCADE`) | `DEFAULT` для часу заїзду/виїзду, `CHECK` для координат і email |
| `RoomTypes` | **1:N** від `Hotels` | `UNIQUE(HotelId, Name)`, `CHECK BasePrice > 0`, `CHECK Capacity 1..10` |
| `Rooms` | **1:N** від `RoomTypes` | **складений FK** `(RoomTypeId, HotelId) → RoomTypes(Id, HotelId)`: тип номера гарантовано з того самого готелю; `UNIQUE(HotelId, RoomNumber)` |
| `Amenities` | довідник | `UNIQUE(Code)`, `CHECK Category` |
| `RoomTypeAmenities` | **M:N** `RoomTypes ↔ Amenities`, **проміжна сутність із власними полями** `AddedAt`, `IsComplimentary`, `ExtraCharge` | `CHECK`: безкоштовна зручність без доплати, платна з доплатою > 0 |

**Індекси:**

| Індекс | Запит |
|---|---|
| `IX_Hotels_City_Stars` (покриваючий, фільтр опублікованих) | пошук готелів у місті за зірковістю |
| `IX_Hotels_Name` | пошук готелю за префіксом назви |
| `IX_RoomTypes_Price_Capacity` | типи номерів у межах бюджету й місткості |
| `IX_Rooms_RoomTypeId` (фільтр `IsActive = 1`) | активні номери певного типу |
| `IX_RoomTypeAmenities_AmenityId` | фільтр «типи номерів зі зручністю X» |

**Довідникові seed-дані** задано з фіксованими ключами через `MERGE`. Це аналог `HasData` в EF Core, тому повторний запуск безпечний.

**Міграції.** `schema.sql` відповідає міграції `V001 InitialCreate`, а журнал версій веде таблиця `dbo.SchemaVersions`. Приклад наступної зміни лежить у `migrations/V002__add_hotel_website.sql`. У Лаб. 03 модель буде відтворено Code First, і міграціями керуватиме EF Core (`dotnet ef migrations add …`, таблиця `__EFMigrationsHistory`).

## 8. Проєкт №3: StayHub_Reviews (MongoDB)

### Колекції

| Колекція | Моделювання | Чому так |
|---|---|---|
| `reviews` | **Embedding:** `author`, `stay`, `subRatings`, `comments[]` (до 50). **Referencing:** `hotelId`, `bookingId` (інші сервіси, без FK), `discussionId` (→ `discussions`) | коментарі завжди читаються разом із відгуком і їх небагато; обговорення може бути довгим, тому винесене |
| `discussions` | **Гібрид:** вбудоване прев'ю `lastMessages[]` (≤ 3) + лічильник `messagesCount`; повні повідомлення лежать у `messages` | сторінка готелю показує прев'ю без `$lookup`, а сама гілка може мати тисячі повідомлень |
| `messages` | **Referencing** `discussionId`; гнучкі поля `attachments`, `replyTo`, `reactions`, `editedAt` | необмежена кількість, тому окрема колекція з індексом `(discussionId, createdAt)` |
| `hotelRatings` | Read model, `_id = hotelId`, вкладений об'єкт `distribution` | денормалізований рейтинг для швидкого читання; перераховується `$group` + `$merge` |

**Гнучка схема.** В одній колекції `reviews` лежать документи різної структури:

- повний відгук з `bookingId`, `stay`, `subRatings`, `photos`, `comments`, `discussionId`;
- мінімальний відгук старої версії (`schemaVersion: 1`);
- відгук з тегами й іншим набором підоцінок (`nature`, `sauna`, `wifi`);
- англомовний відгук;
- відгук на модерації з полем `moderation`.

`$jsonSchema` перевіряє лише обов'язкове ядро (`hotelId`, `rating 1..5`, `author`, `text`, `status`…) і не забороняє додаткових полів.

**Денормалізація для читання:** `hotelName` і `author.displayName`. Їхні джерела й політику оновлення описано в [таблиці дублювання](#таблиця-політики-дублювання-даних).

### Приклад документа `reviews`

```jsonc
{
  "_id": { "$oid": "6750a0000000000000000001" },
  "hotelId": 1,                                   // посилання на Каталог (без FK)
  "hotelName": "Готель «Буковина»",               // денормалізовано для читання
  "bookingId": 5,                                 // посилання на Booking (без FK)
  "stay": { "checkIn": "2026-11-01", "checkOut": "2026-11-05", "nights": 4 },  // знімок
  "author": { "guestId": 4, "displayName": "John Smith", "country": "GB" },     // вбудований об'єкт
  "rating": 5,
  "subRatings": { "cleanliness": 5, "location": 5, "service": 4, "value": 5 },
  "photos": ["reviews/r1/room.jpg", "reviews/r1/view.jpg"],                     // лише в частини документів
  "comments": [ { "author": "Адміністрація готелю", "kind": "hotelReply",
                  "text": "Дякуємо! Чекаємо на вас знову.", "createdAt": "2026-11-06T09:00:00Z" } ],
  "discussionId": { "$oid": "6750d0000000000000000001" },                       // reference на discussions
  "status": "published",
  "schemaVersion": 2
}
```

Інші приклади лежать у [`Project3.Reviews.Mongo/samples`](../../Project3.Reviews.Mongo/samples).

### Індекси

| Індекс | Запит |
|---|---|
| `ix_reviews_hotel_status_created` `{hotelId, status, createdAt:-1}` | опубліковані відгуки готелю, нові спочатку + пагінація |
| `ix_reviews_hotel_rating` | фільтр/сортування відгуків готелю за оцінкою |
| `ix_reviews_author` `{author.guestId}` | відгуки гостя; оновлення `displayName` подією `GuestUpdated` |
| `ux_reviews_booking` (unique, partial) | один відгук на одне бронювання |
| `tx_reviews_text` (text) | повнотекстовий пошук по `title` і `text` |
| `ix_reviews_photos` (sparse) | відгуки з фото |
| `ix_discussions_hotel_activity`, `ix_discussions_tags` | обговорення готелю за активністю; пошук за тегом |
| `ix_messages_discussion_created` | повідомлення гілки в хронологічному порядку (keyset) |
| `ix_hotelRatings_top` | топ готелів за рейтингом |

### Запити й агрегації (`queries.js`)

- різні набори полів (`$objectToArray`);
- embedding (один `findOne`) і referencing (`$lookup` відгук → обговорення → повідомлення);
- гібридне прев'ю без `$lookup`;
- `$text`-пошук і пошук за вкладеним полем;
- пагінація `skip/limit` і keyset;
- CRUD з `$push`/`$slice` і `$inc`;
- відмова валідатора на `rating: 7`;
- обробник події `HotelRenamed` (`updateMany`);
- середні підоцінки (`$unwind` + `$group`), перерахунок `hotelRatings` (`$merge`), `$facet`, `explain()`.

## 9. Аудит, м'яке видалення, конкурентність, безпека

- **Аудит:** `CreatedAt`, `CreatedBy`, `UpdatedAt`, `UpdatedBy` у `Guests`, `Bookings`, `Hotels`; у `Payments` лише `CreatedAt`/`CreatedBy`, бо платіж незмінний; у `RoomTypes`, `Rooms` скорочений набір. Час зберігається в UTC (`SYSUTCDATETIME()`).
- **М'яке видалення:** `IsDeleted` з фільтрованими індексами `WHERE IsDeleted = 0`, процедура `usp_Booking_SoftDelete`. Пряме `DELETE` для застосунку заборонене (`security.sql`).
- **Оптимістична конкурентність:** `RowVersion ROWVERSION` у `Guests`, `Bookings`, `Hotels`, `RoomTypes`. Бронювання можуть паралельно редагувати гість, рецепція й платіжний колбек. `usp_Booking_ChangeStatus` порівнює `@ExpectedRowVersion`, і в разі розбіжності повертає `50005 Concurrency conflict` замість того, щоб тихо затерти чужі зміни. У Лаб. 03 EF Core використає той самий стовпець через `IsRowVersion()`.
- **Песимістичні блокування** там, де без них не обійтися: `UPDLOCK, HOLDLOCK` під час перевірки доступності номера, щоб два паралельні запити не забронювали той самий номер на ті самі дати.
- **Ключі:** `BIGINT IDENTITY`, бо кожна БД сама генерує свої Id з одного джерела. Ключ компактний і послідовний, без фрагментації кластерного індексу, яку дають випадкові GUID. GUID доречні, коли Id генерують клієнти або кілька вузлів. У MongoDB використовуються `ObjectId`.
- **Найменші привілеї:** `security.sql` створює логін `stayhub_booking_app` з доступом **лише** до `StayHub_Booking`. Він може виконувати процедури, читати дані й синхронізувати `Rooms`, але має `DENY DELETE`.

## 10. Самоперевірка за критеріями приймання

| Критерій | Де перевірити | Результат |
|---|---|---|
| 3 самостійні БД, жодного FK між базами | `SELECT * FROM sys.foreign_keys` (розділ 1 у `tests.sql` обох проєктів) | лише внутрішні FK; `Rooms.HotelId`, `Rooms.Id`, `hotelId`, `bookingId` — логічні посилання |
| 1:1, 1:N, M:N у кожній SQL-БД | ERD, `schema.sql` | Booking: `BookingDetails` / `Guests→Bookings` / `BookingRooms`. Catalog: `HotelDetails` / `Hotels→RoomTypes→Rooms` / `RoomTypeAmenities` |
| PK, FK, UNIQUE, CHECK, DEFAULT, індекси з поясненням | `schema.sql`, розділи 6–7 | ✔ |
| Проєкт №1: 4+ таблиці, CRUD, 4–6 процедур | 7 таблиць, 6 процедур | ✔ |
| Відмова на недопустимому переході | `tests.sql` розділи 2–3 | `50003 Invalid status transition: Confirmed -> CheckedIn`, статус не змінився |
| Проєкт №2: 4–6 сутностей, M:N з власним полем, seed, міграції | 6 сутностей, `RoomTypeAmenities.AddedAt/ExtraCharge`, `seed.sql`, `SchemaVersions` + `V002` | ✔ |
| Проєкт №3: 3–4 колекції, embedding/referencing/гібрид, різна структура | 4 колекції, `queries.js` розділи 1–4 | ✔ |
| Політика дублювання для кожного поля | [розділ 2](#таблиця-політики-дублювання-даних) | ✔ |
| Повторний seed без дублікатів | повторний запуск `deploy.ps1` | кількість рядків/документів не змінюється |
