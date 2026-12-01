/* =====================================================================
   Проєкт №2 — StayHub.Catalog (контекст «Каталог готелів і номерів»)
   Крок 2. Схема (DDL) — міграція V001 "InitialCreate"
   Технологія доступу: EF Core Code First + Fluent API (Лаб. 03)

   Сутності (6): Hotel, HotelDetail, RoomType, Room, Amenity, RoomTypeAmenity
   Зв'язки:
     1:1  Hotels    <-> HotelDetails        (PK = FK HotelDetails.HotelId)
     1:N  Hotels    -> RoomTypes            (FK RoomTypes.HotelId)
     1:N  RoomTypes -> Rooms                (FK Rooms.RoomTypeId, складений FK з HotelId)
     M:N  RoomTypes <-> Amenities через RoomTypeAmenities (власні поля AddedAt, IsComplimentary, ExtraCharge)

   Власник даних: цей сервіс є ДЖЕРЕЛОМ ІСТИНИ для готелів, номерів і цін.
   Інші сервіси (Booking, Reviews) зберігають лише Id + копії/знімки полів.
   Hotels.AverageRating / ReviewsCount — копія з сервісу Reviews (оновлюється подіями).

   Первинні ключі: BIGINT IDENTITY (Amenities — INT: малий довідник).
   Id генерує лише Каталог; інші сервіси отримують їх у подіях.
   ===================================================================== */
USE StayHub_Catalog;
GO
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

/* ---------- Журнал версій схеми (до появи __EFMigrationsHistory у Лаб. 03) ---------- */
IF OBJECT_ID(N'dbo.SchemaVersions', N'U') IS NULL
CREATE TABLE dbo.SchemaVersions (
    Version     NVARCHAR(50)  NOT NULL CONSTRAINT PK_SchemaVersions PRIMARY KEY,
    Description NVARCHAR(300) NOT NULL,
    AppliedAt   DATETIME2(3)  NOT NULL CONSTRAINT DF_SchemaVersions_AppliedAt DEFAULT (SYSUTCDATETIME())
);
GO

/* ---------- Hotels ---------- */
IF OBJECT_ID(N'dbo.Hotels', N'U') IS NULL
CREATE TABLE dbo.Hotels (
    Id            BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Hotels PRIMARY KEY,
    Name          NVARCHAR(200) NOT NULL,
    Slug          NVARCHAR(200) NOT NULL,
    City          NVARCHAR(100) NOT NULL,
    Address       NVARCHAR(300) NOT NULL,
    StarRating    TINYINT       NOT NULL,
    AverageRating DECIMAL(3,2)  NULL,      -- копія з Reviews (оновлюється подіями)
    ReviewsCount  INT           NOT NULL CONSTRAINT DF_Hotels_ReviewsCount DEFAULT (0),
    IsPublished   BIT           NOT NULL CONSTRAINT DF_Hotels_IsPublished DEFAULT (1),
    CreatedAt     DATETIME2(3)  NOT NULL CONSTRAINT DF_Hotels_CreatedAt DEFAULT (SYSUTCDATETIME()),
    CreatedBy     NVARCHAR(100) NULL,
    UpdatedAt     DATETIME2(3)  NULL,
    UpdatedBy     NVARCHAR(100) NULL,
    IsDeleted     BIT           NOT NULL CONSTRAINT DF_Hotels_IsDeleted DEFAULT (0),
    RowVersion    ROWVERSION    NOT NULL,
    CONSTRAINT UQ_Hotels_Slug         UNIQUE (Slug),
    CONSTRAINT CK_Hotels_StarRating   CHECK (StarRating BETWEEN 1 AND 5),
    CONSTRAINT CK_Hotels_AvgRating    CHECK (AverageRating IS NULL OR AverageRating BETWEEN 1 AND 5),
    CONSTRAINT CK_Hotels_ReviewsCount CHECK (ReviewsCount >= 0)
);
GO

/* ---------- HotelDetails (1:1) ---------- */
IF OBJECT_ID(N'dbo.HotelDetails', N'U') IS NULL
CREATE TABLE dbo.HotelDetails (
    HotelId      BIGINT          NOT NULL CONSTRAINT PK_HotelDetails PRIMARY KEY,
    Description  NVARCHAR(MAX)   NULL,
    CheckInTime  TIME(0)         NOT NULL CONSTRAINT DF_HotelDetails_CheckIn  DEFAULT ('14:00'),
    CheckOutTime TIME(0)         NOT NULL CONSTRAINT DF_HotelDetails_CheckOut DEFAULT ('12:00'),
    Phone        NVARCHAR(30)    NULL,
    Email        NVARCHAR(256)   NULL,
    Latitude     DECIMAL(9,6)    NULL,
    Longitude    DECIMAL(9,6)    NULL,
    CONSTRAINT FK_HotelDetails_Hotels FOREIGN KEY (HotelId) REFERENCES dbo.Hotels (Id) ON DELETE CASCADE,
    CONSTRAINT CK_HotelDetails_Lat    CHECK (Latitude  IS NULL OR Latitude  BETWEEN -90  AND 90),
    CONSTRAINT CK_HotelDetails_Lon    CHECK (Longitude IS NULL OR Longitude BETWEEN -180 AND 180),
    CONSTRAINT CK_HotelDetails_Email  CHECK (Email IS NULL OR Email LIKE N'%_@_%._%')
);
GO

/* ---------- RoomTypes (1:N від Hotels) ---------- */
IF OBJECT_ID(N'dbo.RoomTypes', N'U') IS NULL
CREATE TABLE dbo.RoomTypes (
    Id          BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_RoomTypes PRIMARY KEY,
    HotelId     BIGINT        NOT NULL,
    Name        NVARCHAR(100) NOT NULL,
    Capacity    TINYINT       NOT NULL,
    BasePrice   DECIMAL(10,2) NOT NULL,
    AreaSqm     DECIMAL(6,1)  NULL,
    BedType     NVARCHAR(30)  NOT NULL CONSTRAINT DF_RoomTypes_BedType DEFAULT (N'Double'),
    CreatedAt   DATETIME2(3)  NOT NULL CONSTRAINT DF_RoomTypes_CreatedAt DEFAULT (SYSUTCDATETIME()),
    UpdatedAt   DATETIME2(3)  NULL,
    IsDeleted   BIT           NOT NULL CONSTRAINT DF_RoomTypes_IsDeleted DEFAULT (0),
    RowVersion  ROWVERSION    NOT NULL,
    -- 1:N. Без каскаду: тип номера з номерами не можна видалити разом із готелем випадково
    CONSTRAINT FK_RoomTypes_Hotels    FOREIGN KEY (HotelId) REFERENCES dbo.Hotels (Id) ON DELETE NO ACTION,
    CONSTRAINT UQ_RoomTypes_HotelName UNIQUE (HotelId, Name),
    CONSTRAINT UQ_RoomTypes_IdHotel   UNIQUE (Id, HotelId),     -- ціль для складеного FK з Rooms
    CONSTRAINT CK_RoomTypes_Capacity  CHECK (Capacity BETWEEN 1 AND 10),
    CONSTRAINT CK_RoomTypes_Price     CHECK (BasePrice > 0),
    CONSTRAINT CK_RoomTypes_Area      CHECK (AreaSqm IS NULL OR AreaSqm > 0),
    CONSTRAINT CK_RoomTypes_BedType   CHECK (BedType IN (N'Single', N'Double', N'Twin', N'King', N'Bunk'))
);
GO

/* ---------- Rooms (1:N від RoomTypes) ---------- */
IF OBJECT_ID(N'dbo.Rooms', N'U') IS NULL
CREATE TABLE dbo.Rooms (
    Id          BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Rooms PRIMARY KEY,
    HotelId     BIGINT       NOT NULL,
    RoomTypeId  BIGINT       NOT NULL,
    RoomNumber  NVARCHAR(10) NOT NULL,
    Floor       SMALLINT     NOT NULL CONSTRAINT DF_Rooms_Floor DEFAULT (1),
    IsActive    BIT          NOT NULL CONSTRAINT DF_Rooms_IsActive DEFAULT (1),
    CreatedAt   DATETIME2(3) NOT NULL CONSTRAINT DF_Rooms_CreatedAt DEFAULT (SYSUTCDATETIME()),
    UpdatedAt   DATETIME2(3) NULL,
    -- складений FK гарантує, що тип номера належить тому самому готелю
    CONSTRAINT FK_Rooms_RoomTypes FOREIGN KEY (RoomTypeId, HotelId) REFERENCES dbo.RoomTypes (Id, HotelId) ON DELETE NO ACTION,
    CONSTRAINT UQ_Rooms_HotelNumber UNIQUE (HotelId, RoomNumber),
    CONSTRAINT CK_Rooms_Floor CHECK (Floor BETWEEN -2 AND 200)
);
GO

/* ---------- Amenities (довідник зручностей) ---------- */
IF OBJECT_ID(N'dbo.Amenities', N'U') IS NULL
CREATE TABLE dbo.Amenities (
    Id        INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Amenities PRIMARY KEY,
    Code      VARCHAR(40)   NOT NULL,
    Name      NVARCHAR(100) NOT NULL,
    Category  NVARCHAR(30)  NOT NULL,
    CONSTRAINT UQ_Amenities_Code     UNIQUE (Code),
    CONSTRAINT CK_Amenities_Code     CHECK (Code NOT LIKE '%[^a-z0-9-]%'),
    CONSTRAINT CK_Amenities_Category CHECK (Category IN (N'Room', N'Bathroom', N'Tech', N'Food', N'Wellness'))
);
GO

/* ---------- RoomTypeAmenities: M:N з власними полями ---------- */
IF OBJECT_ID(N'dbo.RoomTypeAmenities', N'U') IS NULL
CREATE TABLE dbo.RoomTypeAmenities (
    RoomTypeId      BIGINT        NOT NULL,
    AmenityId       INT           NOT NULL,
    AddedAt         DATETIME2(3)  NOT NULL CONSTRAINT DF_RoomTypeAmenities_AddedAt DEFAULT (SYSUTCDATETIME()),
    IsComplimentary BIT           NOT NULL CONSTRAINT DF_RoomTypeAmenities_IsCompl DEFAULT (1),
    ExtraCharge     DECIMAL(10,2) NULL,
    CONSTRAINT PK_RoomTypeAmenities PRIMARY KEY (RoomTypeId, AmenityId),
    -- каскад: зв'язок не має сенсу без будь-якої зі сторін
    CONSTRAINT FK_RoomTypeAmenities_RoomTypes FOREIGN KEY (RoomTypeId) REFERENCES dbo.RoomTypes (Id) ON DELETE CASCADE,
    CONSTRAINT FK_RoomTypeAmenities_Amenities FOREIGN KEY (AmenityId)  REFERENCES dbo.Amenities (Id) ON DELETE CASCADE,
    -- безкоштовна -> без доплати; платна -> доплата > 0
    CONSTRAINT CK_RoomTypeAmenities_Charge CHECK (
        (IsComplimentary = 1 AND ExtraCharge IS NULL) OR
        (IsComplimentary = 0 AND ExtraCharge > 0))
);
GO

/* =====================================================================
   ІНДЕКСИ — кожен під конкретний запит
   ===================================================================== */

-- Запит: «пошук готелів у місті за зірковістю» (головна сторінка каталогу)
--   WHERE City = @city AND StarRating >= @stars AND IsPublished = 1 AND IsDeleted = 0
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Hotels_City_Stars' AND object_id = OBJECT_ID(N'dbo.Hotels'))
CREATE INDEX IX_Hotels_City_Stars
    ON dbo.Hotels (City, StarRating)
    INCLUDE (Name, Slug, AverageRating, ReviewsCount)
    WHERE IsDeleted = 0 AND IsPublished = 1;
GO

-- Запит: «пошук готелю за назвою (префікс)»  WHERE Name LIKE @prefix + '%'
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Hotels_Name' AND object_id = OBJECT_ID(N'dbo.Hotels'))
CREATE INDEX IX_Hotels_Name ON dbo.Hotels (Name) WHERE IsDeleted = 0;
GO

-- Запит: «типи номерів у межах бюджету й місткості»
--   WHERE BasePrice BETWEEN @min AND @max AND Capacity >= @guests
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_RoomTypes_Price_Capacity' AND object_id = OBJECT_ID(N'dbo.RoomTypes'))
CREATE INDEX IX_RoomTypes_Price_Capacity
    ON dbo.RoomTypes (BasePrice, Capacity)
    INCLUDE (HotelId, Name)
    WHERE IsDeleted = 0;
GO

-- Запит: «активні номери певного типу» (розклад доступності, події RoomUpdated)
--   WHERE RoomTypeId = @t AND IsActive = 1
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Rooms_RoomTypeId' AND object_id = OBJECT_ID(N'dbo.Rooms'))
CREATE INDEX IX_Rooms_RoomTypeId
    ON dbo.Rooms (RoomTypeId)
    INCLUDE (RoomNumber, Floor)
    WHERE IsActive = 1;
GO

-- Запит: «типи номерів із зручністю X» (фільтр «є Wi-Fi»)
--   PK (RoomTypeId, AmenityId) не допомагає шукати за AmenityId
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_RoomTypeAmenities_AmenityId' AND object_id = OBJECT_ID(N'dbo.RoomTypeAmenities'))
CREATE INDEX IX_RoomTypeAmenities_AmenityId ON dbo.RoomTypeAmenities (AmenityId) INCLUDE (IsComplimentary);
GO

/* =====================================================================
   Представлення для читання (картка готелю у списку)
   ===================================================================== */
CREATE OR ALTER VIEW dbo.vw_HotelCatalog
AS
SELECT h.Id, h.Name, h.Slug, h.City, h.StarRating, h.AverageRating, h.ReviewsCount,
       MIN(rt.BasePrice) AS PriceFrom,
       MAX(rt.Capacity)  AS MaxCapacity,
       COUNT(DISTINCT r.Id) AS RoomsCount
FROM dbo.Hotels AS h
LEFT JOIN dbo.RoomTypes AS rt ON rt.HotelId = h.Id AND rt.IsDeleted = 0
LEFT JOIN dbo.Rooms     AS r  ON r.RoomTypeId = rt.Id AND r.IsActive = 1
WHERE h.IsDeleted = 0 AND h.IsPublished = 1
GROUP BY h.Id, h.Name, h.Slug, h.City, h.StarRating, h.AverageRating, h.ReviewsCount;
GO

IF NOT EXISTS (SELECT 1 FROM dbo.SchemaVersions WHERE Version = N'V001')
    INSERT INTO dbo.SchemaVersions (Version, Description) VALUES (N'V001', N'InitialCreate: 6 entities, keys, constraints, indexes');
GO
