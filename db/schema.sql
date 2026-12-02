/* =====================================================================
   Проєкт №1 — StayHub.Booking (контекст «Бронювання»)
   Крок 2. Схема (DDL): таблиці, ключі, обмеження, індекси, представлення
   Технологія доступу: ADO.NET + Dapper (Лаб. 02)

   Зв'язки всередині БД:
     1:N  Guests   -> Bookings              (FK Bookings.GuestId)
     1:1  Bookings <-> BookingDetails       (PK = FK BookingDetails.BookingId)
     M:N  Bookings <-> Rooms через BookingRooms (2 FK + власні поля-знімки)
     1:N  Bookings -> BookingStatusHistory, Bookings -> Payments

   Міжсервісні посилання (БЕЗ FOREIGN KEY на інші БД):
     Rooms.Id / Rooms.HotelId -> StayHub_Catalog (Rooms.Id / Hotels.Id)
     Rooms — локальна копія довідника Каталогу, оновлюється подіями.

   Вибір первинних ключів: BIGINT IDENTITY — рядки створюються лише
   цим сервісом (одне джерело вставки), ключ компактний і послідовний
   (немає фрагментації кластерного індексу, як у випадкових GUID).
   Виняток: Rooms.Id — БЕЗ IDENTITY, бо це той самий Id, що й у Каталозі.

   Скрипт ідемпотентний: повторний запуск нічого не ламає.
   ===================================================================== */
USE StayHub_Booking;
GO
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

/* ---------------------------------------------------------------------
   Guests — гість (власник даних: цей контекст). Аналог Buyer в eShop.
   --------------------------------------------------------------------- */
IF OBJECT_ID(N'dbo.Guests', N'U') IS NULL
CREATE TABLE dbo.Guests (
    Id          BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Guests PRIMARY KEY,
    Email       NVARCHAR(256)  NOT NULL,
    FullName    NVARCHAR(200)  NOT NULL,
    Phone       NVARCHAR(30)   NULL,
    Country     CHAR(2)        NOT NULL CONSTRAINT DF_Guests_Country DEFAULT ('UA'),
    -- аудит / soft delete / конкурентність
    CreatedAt   DATETIME2(3)   NOT NULL CONSTRAINT DF_Guests_CreatedAt DEFAULT (SYSUTCDATETIME()),
    CreatedBy   NVARCHAR(100)  NULL,
    UpdatedAt   DATETIME2(3)   NULL,
    UpdatedBy   NVARCHAR(100)  NULL,
    IsDeleted   BIT            NOT NULL CONSTRAINT DF_Guests_IsDeleted DEFAULT (0),
    RowVersion  ROWVERSION     NOT NULL,
    CONSTRAINT UQ_Guests_Email    UNIQUE (Email),
    CONSTRAINT CK_Guests_Email    CHECK (Email LIKE N'%_@_%._%'),
    CONSTRAINT CK_Guests_FullName CHECK (LEN(LTRIM(RTRIM(FullName))) >= 2)
);
GO

/* ---------------------------------------------------------------------
   Rooms — ЛОКАЛЬНА КОПІЯ довідника номерів з Каталогу (read model).
   Id = Rooms.Id у StayHub_Catalog. FOREIGN KEY на Каталог НЕМАЄ.
   Оновлюється подіями RoomUpdated / HotelRenamed / RoomDeactivated.
   --------------------------------------------------------------------- */
IF OBJECT_ID(N'dbo.Rooms', N'U') IS NULL
CREATE TABLE dbo.Rooms (
    Id            BIGINT        NOT NULL CONSTRAINT PK_Rooms PRIMARY KEY, -- той самий Id, що в Каталозі
    HotelId       BIGINT        NOT NULL,                                 -- посилання на Каталог без FK
    HotelName     NVARCHAR(200) NOT NULL,
    RoomNumber    NVARCHAR(10)  NOT NULL,
    RoomTypeName  NVARCHAR(100) NOT NULL,
    Capacity      TINYINT       NOT NULL CONSTRAINT CK_Rooms_Capacity CHECK (Capacity BETWEEN 1 AND 10),
    PricePerNight DECIMAL(10,2) NOT NULL CONSTRAINT CK_Rooms_Price CHECK (PricePerNight > 0),
    IsActive      BIT           NOT NULL CONSTRAINT DF_Rooms_IsActive DEFAULT (1),
    SyncedAt      DATETIME2(3)  NOT NULL CONSTRAINT DF_Rooms_SyncedAt DEFAULT (SYSUTCDATETIME()),
    CONSTRAINT UQ_Rooms_Hotel_RoomNumber UNIQUE (HotelId, RoomNumber)
);
GO

/* ---------------------------------------------------------------------
   Bookings — корінь агрегату «Бронювання». Аналог Order в eShop.
   Статуси (аналог OrderStatus):
     Pending -> Confirmed -> Paid -> CheckedIn -> CheckedOut
     Cancelled — лише з Pending або Confirmed (до оплати).
   --------------------------------------------------------------------- */
IF OBJECT_ID(N'dbo.Bookings', N'U') IS NULL
CREATE TABLE dbo.Bookings (
    Id            BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Bookings PRIMARY KEY,
    BookingNumber NVARCHAR(20)  NOT NULL,
    GuestId       BIGINT        NOT NULL,
    CheckInDate   DATE          NOT NULL,
    CheckOutDate  DATE          NOT NULL,
    Status        NVARCHAR(20)  NOT NULL CONSTRAINT DF_Bookings_Status DEFAULT (N'Pending'),
    TotalAmount   DECIMAL(12,2) NOT NULL CONSTRAINT DF_Bookings_Total DEFAULT (0),
    Currency      CHAR(3)       NOT NULL CONSTRAINT DF_Bookings_Currency DEFAULT ('UAH'),
    -- аудит / soft delete / конкурентність
    CreatedAt     DATETIME2(3)  NOT NULL CONSTRAINT DF_Bookings_CreatedAt DEFAULT (SYSUTCDATETIME()),
    CreatedBy     NVARCHAR(100) NULL,
    UpdatedAt     DATETIME2(3)  NULL,
    UpdatedBy     NVARCHAR(100) NULL,
    IsDeleted     BIT           NOT NULL CONSTRAINT DF_Bookings_IsDeleted DEFAULT (0),
    RowVersion    ROWVERSION    NOT NULL,
    CONSTRAINT UQ_Bookings_Number UNIQUE (BookingNumber),
    -- 1:N Guests -> Bookings. Без каскаду: гостя з історією бронювань видаляти не можна.
    CONSTRAINT FK_Bookings_Guests FOREIGN KEY (GuestId) REFERENCES dbo.Guests (Id) ON DELETE NO ACTION,
    CONSTRAINT CK_Bookings_Dates  CHECK (CheckOutDate > CheckInDate),
    CONSTRAINT CK_Bookings_Status CHECK (Status IN (N'Pending', N'Confirmed', N'Paid', N'CheckedIn', N'CheckedOut', N'Cancelled')),
    CONSTRAINT CK_Bookings_Total  CHECK (TotalAmount >= 0),
    CONSTRAINT CK_Bookings_Currency CHECK (Currency IN ('UAH', 'EUR', 'USD'))
);
GO

/* ---------------------------------------------------------------------
   BookingDetails — 1:1 з Bookings (PK одночасно є FK).
   Каскадне видалення доречне: деталі не існують без бронювання.
   --------------------------------------------------------------------- */
IF OBJECT_ID(N'dbo.BookingDetails', N'U') IS NULL
CREATE TABLE dbo.BookingDetails (
    BookingId            BIGINT         NOT NULL CONSTRAINT PK_BookingDetails PRIMARY KEY,
    AdultsCount          TINYINT        NOT NULL CONSTRAINT DF_BookingDetails_Adults DEFAULT (1),
    ChildrenCount        TINYINT        NOT NULL CONSTRAINT DF_BookingDetails_Children DEFAULT (0),
    EstimatedArrivalTime TIME(0)        NULL,
    ContactPhone         NVARCHAR(30)   NULL,
    SpecialRequests      NVARCHAR(1000) NULL,
    CONSTRAINT FK_BookingDetails_Bookings FOREIGN KEY (BookingId) REFERENCES dbo.Bookings (Id) ON DELETE CASCADE,
    CONSTRAINT CK_BookingDetails_Adults   CHECK (AdultsCount BETWEEN 1 AND 20),
    CONSTRAINT CK_BookingDetails_Children CHECK (ChildrenCount BETWEEN 0 AND 20)
);
GO

/* ---------------------------------------------------------------------
   BookingRooms — M:N Bookings <-> Rooms (проміжна таблиця, аналог OrderItem).
   HotelName, RoomNumber, RoomTypeName, PricePerNight — ЗНІМОК на момент
   бронювання: НЕ оновлюються, навіть якщо Каталог змінить ціну/назву.
   --------------------------------------------------------------------- */
IF OBJECT_ID(N'dbo.BookingRooms', N'U') IS NULL
CREATE TABLE dbo.BookingRooms (
    BookingId     BIGINT        NOT NULL,
    RoomId        BIGINT        NOT NULL,
    HotelName     NVARCHAR(200) NOT NULL,   -- знімок
    RoomNumber    NVARCHAR(10)  NOT NULL,   -- знімок
    RoomTypeName  NVARCHAR(100) NOT NULL,   -- знімок
    PricePerNight DECIMAL(10,2) NOT NULL,   -- знімок
    Nights        SMALLINT      NOT NULL,
    Discount      DECIMAL(12,2) NOT NULL CONSTRAINT DF_BookingRooms_Discount DEFAULT (0),
    LineTotal     AS (CONVERT(DECIMAL(12,2), PricePerNight * Nights - Discount)) PERSISTED,
    CONSTRAINT PK_BookingRooms PRIMARY KEY (BookingId, RoomId),
    CONSTRAINT FK_BookingRooms_Bookings FOREIGN KEY (BookingId) REFERENCES dbo.Bookings (Id) ON DELETE CASCADE,
    CONSTRAINT FK_BookingRooms_Rooms    FOREIGN KEY (RoomId)    REFERENCES dbo.Rooms (Id)    ON DELETE NO ACTION,
    CONSTRAINT CK_BookingRooms_Price    CHECK (PricePerNight > 0),
    CONSTRAINT CK_BookingRooms_Nights   CHECK (Nights > 0),
    CONSTRAINT CK_BookingRooms_Discount CHECK (Discount >= 0 AND Discount <= PricePerNight * Nights)
);
GO

/* ---------------------------------------------------------------------
   BookingStatusHistory — журнал переходів статусів (1:N).
   --------------------------------------------------------------------- */
IF OBJECT_ID(N'dbo.BookingStatusHistory', N'U') IS NULL
CREATE TABLE dbo.BookingStatusHistory (
    Id         BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_BookingStatusHistory PRIMARY KEY,
    BookingId  BIGINT        NOT NULL,
    OldStatus  NVARCHAR(20)  NULL,
    NewStatus  NVARCHAR(20)  NOT NULL,
    ChangedAt  DATETIME2(3)  NOT NULL CONSTRAINT DF_BookingStatusHistory_ChangedAt DEFAULT (SYSUTCDATETIME()),
    ChangedBy  NVARCHAR(100) NULL,
    Reason     NVARCHAR(500) NULL,
    CONSTRAINT FK_BookingStatusHistory_Bookings FOREIGN KEY (BookingId) REFERENCES dbo.Bookings (Id) ON DELETE CASCADE,
    CONSTRAINT CK_BookingStatusHistory_NewStatus CHECK (NewStatus IN (N'Pending', N'Confirmed', N'Paid', N'CheckedIn', N'CheckedOut', N'Cancelled'))
);
GO

/* ---------------------------------------------------------------------
   Payments — платежі за бронювання (1:N). Аналог PaymentRecord.
   Без каскаду: фінансові записи не можна видалити разом із бронюванням.
   --------------------------------------------------------------------- */
IF OBJECT_ID(N'dbo.Payments', N'U') IS NULL
CREATE TABLE dbo.Payments (
    Id                    BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Payments PRIMARY KEY,
    BookingId             BIGINT        NOT NULL,
    Amount                DECIMAL(12,2) NOT NULL,
    Method                NVARCHAR(20)  NOT NULL,
    ExternalTransactionId NVARCHAR(100) NULL,
    PaidAt                DATETIME2(3)  NOT NULL CONSTRAINT DF_Payments_PaidAt DEFAULT (SYSUTCDATETIME()),
    CreatedAt             DATETIME2(3)  NOT NULL CONSTRAINT DF_Payments_CreatedAt DEFAULT (SYSUTCDATETIME()),
    CreatedBy             NVARCHAR(100) NULL,
    CONSTRAINT FK_Payments_Bookings FOREIGN KEY (BookingId) REFERENCES dbo.Bookings (Id) ON DELETE NO ACTION,
    CONSTRAINT CK_Payments_Amount   CHECK (Amount > 0),
    CONSTRAINT CK_Payments_Method   CHECK (Method IN (N'Card', N'Cash', N'BankTransfer'))
);
GO

/* =====================================================================
   ІНДЕКСИ — кожен під конкретний запит
   ===================================================================== */

-- Запит: «бронювання гостя з певним статусом» (кабінет гостя, Лаб. 02)
--   SELECT ... FROM Bookings WHERE GuestId = @g AND Status = @s AND IsDeleted = 0
-- Покриваючий + фільтрований (лише «живі» записи).
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Bookings_GuestId_Status' AND object_id = OBJECT_ID(N'dbo.Bookings'))
CREATE INDEX IX_Bookings_GuestId_Status
    ON dbo.Bookings (GuestId, Status)
    INCLUDE (BookingNumber, CheckInDate, CheckOutDate, TotalAmount)
    WHERE IsDeleted = 0;
GO

-- Запит: «заїзди на дату / за період» (рецепція), а також пагінація за датою
--   SELECT ... FROM Bookings WHERE CheckInDate BETWEEN @from AND @to AND IsDeleted = 0
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Bookings_CheckInDate' AND object_id = OBJECT_ID(N'dbo.Bookings'))
CREATE INDEX IX_Bookings_CheckInDate
    ON dbo.Bookings (CheckInDate, CheckOutDate)
    INCLUDE (Status, GuestId)
    WHERE IsDeleted = 0;
GO

-- Запит: перевірка доступності номера в usp_Booking_Create
--   ... FROM BookingRooms br JOIN Bookings b ON b.Id = br.BookingId WHERE br.RoomId = @room ...
-- PK (BookingId, RoomId) не допомагає шукати за RoomId — потрібен окремий індекс.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_BookingRooms_RoomId' AND object_id = OBJECT_ID(N'dbo.BookingRooms'))
CREATE INDEX IX_BookingRooms_RoomId ON dbo.BookingRooms (RoomId) INCLUDE (BookingId);
GO

-- Запит: «історія статусів бронювання за часом» (usp_Booking_GetById)
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_BookingStatusHistory_BookingId' AND object_id = OBJECT_ID(N'dbo.BookingStatusHistory'))
CREATE INDEX IX_BookingStatusHistory_BookingId ON dbo.BookingStatusHistory (BookingId, ChangedAt);
GO

-- Запит: «сума сплачених коштів за бронювання» (usp_Payment_Add, usp_Booking_ChangeStatus -> Paid)
--   SELECT SUM(Amount) FROM Payments WHERE BookingId = @b
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Payments_BookingId' AND object_id = OBJECT_ID(N'dbo.Payments'))
CREATE INDEX IX_Payments_BookingId ON dbo.Payments (BookingId) INCLUDE (Amount);
GO

-- Запит/обмеження: захист від повторної обробки того самого платежу від платіжного шлюзу
--   (ідемпотентність колбека). Фільтрований UNIQUE — NULL допускається багато разів.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_Payments_ExternalTransactionId' AND object_id = OBJECT_ID(N'dbo.Payments'))
CREATE UNIQUE INDEX UX_Payments_ExternalTransactionId
    ON dbo.Payments (ExternalTransactionId)
    WHERE ExternalTransactionId IS NOT NULL;
GO

-- Запит: «номери готелю» (вибір номерів при бронюванні, синхронізація подій HotelRenamed)
--   SELECT ... FROM Rooms WHERE HotelId = @h AND IsActive = 1
-- (UQ_Rooms_Hotel_RoomNumber вже починається з HotelId, але цей індекс фільтрований і покриваючий)
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Rooms_HotelId_Active' AND object_id = OBJECT_ID(N'dbo.Rooms'))
CREATE INDEX IX_Rooms_HotelId_Active
    ON dbo.Rooms (HotelId)
    INCLUDE (RoomNumber, RoomTypeName, Capacity, PricePerNight)
    WHERE IsActive = 1;
GO

/* =====================================================================
   ПРЕДСТАВЛЕННЯ для читання (денормалізоване, без змін 3НФ таблиць)
   ===================================================================== */
CREATE OR ALTER VIEW dbo.vw_BookingSummary
AS
SELECT
    b.Id,
    b.BookingNumber,
    b.Status,
    b.CheckInDate,
    b.CheckOutDate,
    DATEDIFF(DAY, b.CheckInDate, b.CheckOutDate)          AS Nights,
    b.TotalAmount,
    b.Currency,
    ISNULL(p.PaidAmount, 0)                               AS PaidAmount,
    b.TotalAmount - ISNULL(p.PaidAmount, 0)               AS AmountDue,
    g.Id       AS GuestId,
    g.FullName AS GuestName,
    g.Email    AS GuestEmail,
    r.RoomsCount,
    r.Hotels,
    b.CreatedAt
FROM dbo.Bookings AS b
JOIN dbo.Guests   AS g ON g.Id = b.GuestId
OUTER APPLY (SELECT SUM(pay.Amount) AS PaidAmount
             FROM dbo.Payments AS pay WHERE pay.BookingId = b.Id) AS p
OUTER APPLY (SELECT COUNT(*) AS RoomsCount,
                    STRING_AGG(CONCAT(br.HotelName, N' #', br.RoomNumber), N', ') AS Hotels
             FROM dbo.BookingRooms AS br WHERE br.BookingId = b.Id) AS r
WHERE b.IsDeleted = 0;
GO

/* ---------------------------------------------------------------------
   Лаб. 08: ProcessedEvents — журнал оброблених інтеграційних подій (ідемпотентність споживача).
   EventId — PRIMARY KEY: повторна доставка тієї самої події дає порушення ключа (помилка 2627)
   і обробка пропускається. Запис робиться в ОДНІЙ транзакції з оновленням копії даних (dbo.Rooms).
   --------------------------------------------------------------------- */
IF OBJECT_ID(N'dbo.ProcessedEvents', N'U') IS NULL
CREATE TABLE dbo.ProcessedEvents (
    EventId     UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_ProcessedEvents PRIMARY KEY,
    EventType   NVARCHAR(100)    NOT NULL,
    OccurredAt  DATETIME2(3)     NOT NULL,
    ProcessedAt DATETIME2(3)     NOT NULL CONSTRAINT DF_ProcessedEvents_ProcessedAt DEFAULT (SYSUTCDATETIME())
);
GO
