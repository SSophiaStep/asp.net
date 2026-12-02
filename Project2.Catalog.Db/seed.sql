/* =====================================================================
   Проєкт №2 — StayHub.Catalog
   Крок 3. Початкові довідникові дані (ідемпотентно, MERGE за ключем)
   Ключі задаються явно (як HasData в EF Core) — ті самі Id, що використовує
   копія довідника в StayHub_Booking.Rooms і поле hotelId у MongoDB.
   ===================================================================== */
USE StayHub_Catalog;
GO
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;   -- потрібно для фільтрованих індексів і обчислюваних колонок
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
GO
SET NOCOUNT ON;
SET XACT_ABORT ON;
GO

/* ---------- Amenities ---------- */
SET IDENTITY_INSERT dbo.Amenities ON;
MERGE dbo.Amenities AS t
USING (VALUES
    (1, 'wifi',         N'Wi-Fi',                N'Tech'),
    (2, 'air-cond',     N'Кондиціонер',          N'Room'),
    (3, 'minibar',      N'Мінібар',              N'Food'),
    (4, 'breakfast',    N'Сніданок',             N'Food'),
    (5, 'bathtub',      N'Ванна',                N'Bathroom'),
    (6, 'sauna',        N'Сауна',                N'Wellness'),
    (7, 'smart-tv',     N'Smart TV',             N'Tech'),
    (8, 'balcony',      N'Балкон',               N'Room')
) AS s (Id, Code, Name, Category)
ON t.Id = s.Id
WHEN MATCHED AND (t.Code <> s.Code OR t.Name <> s.Name OR t.Category <> s.Category) THEN
    UPDATE SET Code = s.Code, Name = s.Name, Category = s.Category
WHEN NOT MATCHED BY TARGET THEN
    INSERT (Id, Code, Name, Category) VALUES (s.Id, s.Code, s.Name, s.Category);
SET IDENTITY_INSERT dbo.Amenities OFF;
GO

/* ---------- Hotels ---------- */
SET IDENTITY_INSERT dbo.Hotels ON;
MERGE dbo.Hotels AS t
USING (VALUES
    (CAST(1 AS BIGINT), N'Готель «Буковина»', N'bukovyna-chernivtsi',  N'Чернівці', N'вул. Головна, 141',          CAST(4 AS TINYINT)),
    (2, N'Карпатські Зорі',   N'karpatski-zori-yaremche', N'Яремче',   N'вул. Свободи, 25',          3),
    (3, N'Lviv Old Town Inn', N'lviv-old-town-inn',       N'Львів',    N'пл. Ринок, 10',             4)
) AS s (Id, Name, Slug, City, Address, StarRating)
ON t.Id = s.Id
WHEN MATCHED AND (t.Name <> s.Name OR t.Slug <> s.Slug OR t.City <> s.City OR t.Address <> s.Address OR t.StarRating <> s.StarRating) THEN
    UPDATE SET Name = s.Name, Slug = s.Slug, City = s.City, Address = s.Address,
               StarRating = s.StarRating, UpdatedAt = SYSUTCDATETIME(), UpdatedBy = N'seed'
WHEN NOT MATCHED BY TARGET THEN
    INSERT (Id, Name, Slug, City, Address, StarRating, CreatedBy)
    VALUES (s.Id, s.Name, s.Slug, s.City, s.Address, s.StarRating, N'seed');
SET IDENTITY_INSERT dbo.Hotels OFF;
GO

/* ---------- HotelDetails (1:1) ---------- */
MERGE dbo.HotelDetails AS t
USING (VALUES
    (CAST(1 AS BIGINT), N'Класичний готель у центрі Чернівців, 5 хв до Резиденції митрополитів.',
        CAST('14:00' AS TIME(0)), CAST('12:00' AS TIME(0)), N'+380372000001', N'info@bukovyna.example.com', CAST(48.290000 AS DECIMAL(9,6)), CAST(25.935000 AS DECIMAL(9,6))),
    (2, N'Дерев''яні шале біля водоспаду Пробій, сауна та чан.',
        '15:00', '11:00', N'+380343400002', N'hello@zori.example.com', 48.453000, 24.556000),
    (3, N'Бутик-готель у будинку XVIII ст. на площі Ринок.',
        '14:00', '12:00', N'+380322000003', NULL, 49.841900, 24.031600)
) AS s (HotelId, Description, CheckInTime, CheckOutTime, Phone, Email, Latitude, Longitude)
ON t.HotelId = s.HotelId
WHEN NOT MATCHED BY TARGET THEN
    INSERT (HotelId, Description, CheckInTime, CheckOutTime, Phone, Email, Latitude, Longitude)
    VALUES (s.HotelId, s.Description, s.CheckInTime, s.CheckOutTime, s.Phone, s.Email, s.Latitude, s.Longitude);
GO

/* ---------- RoomTypes (1:N) ---------- */
SET IDENTITY_INSERT dbo.RoomTypes ON;
MERGE dbo.RoomTypes AS t
USING (VALUES
    (CAST(11 AS BIGINT), CAST(1 AS BIGINT), N'Standard Double', CAST(2 AS TINYINT), CAST(1800.00 AS DECIMAL(10,2)), CAST(18.0 AS DECIMAL(6,1)), N'Double'),
    (12, 1, N'Deluxe',          3, 2900.00, 28.0, N'King'),
    (21, 2, N'Family Chalet',   4, 3500.00, 45.0, N'Double'),
    (22, 2, N'Standard',        2, 1600.00, 16.0, N'Twin'),
    (31, 3, N'Superior King',   2, 2600.00, 22.0, N'King')
) AS s (Id, HotelId, Name, Capacity, BasePrice, AreaSqm, BedType)
ON t.Id = s.Id
WHEN MATCHED AND (t.Name <> s.Name OR t.Capacity <> s.Capacity OR t.BasePrice <> s.BasePrice) THEN
    UPDATE SET Name = s.Name, Capacity = s.Capacity, BasePrice = s.BasePrice,
               AreaSqm = s.AreaSqm, BedType = s.BedType, UpdatedAt = SYSUTCDATETIME()
WHEN NOT MATCHED BY TARGET THEN
    INSERT (Id, HotelId, Name, Capacity, BasePrice, AreaSqm, BedType)
    VALUES (s.Id, s.HotelId, s.Name, s.Capacity, s.BasePrice, s.AreaSqm, s.BedType);
SET IDENTITY_INSERT dbo.RoomTypes OFF;
GO

/* ---------- Rooms (1:N) ---------- */
SET IDENTITY_INSERT dbo.Rooms ON;
MERGE dbo.Rooms AS t
USING (VALUES
    (CAST(101 AS BIGINT), CAST(1 AS BIGINT), CAST(11 AS BIGINT), N'101', CAST(1 AS SMALLINT)),
    (102, 1, 11, N'102', 1),
    (103, 1, 12, N'201', 2),
    (201, 2, 21, N'A1',  1),
    (202, 2, 22, N'B2',  2),
    (301, 3, 31, N'12',  1),
    (302, 3, 31, N'14',  1)
) AS s (Id, HotelId, RoomTypeId, RoomNumber, Floor)
ON t.Id = s.Id
WHEN NOT MATCHED BY TARGET THEN
    INSERT (Id, HotelId, RoomTypeId, RoomNumber, Floor)
    VALUES (s.Id, s.HotelId, s.RoomTypeId, s.RoomNumber, s.Floor);
SET IDENTITY_INSERT dbo.Rooms OFF;
GO

/* ---------- RoomTypeAmenities (M:N з власними полями) ---------- */
MERGE dbo.RoomTypeAmenities AS t
USING (VALUES
    (CAST(11 AS BIGINT), 1, CAST(1 AS BIT), CAST(NULL AS DECIMAL(10,2))),
    (11, 2, 1, NULL),
    (11, 4, 0, 250.00),
    (12, 1, 1, NULL),
    (12, 2, 1, NULL),
    (12, 3, 1, NULL),
    (12, 4, 1, NULL),
    (12, 5, 1, NULL),
    (12, 7, 1, NULL),
    (21, 1, 1, NULL),
    (21, 4, 1, NULL),
    (21, 6, 0, 800.00),
    (21, 8, 1, NULL),
    (22, 1, 1, NULL),
    (31, 1, 1, NULL),
    (31, 2, 1, NULL),
    (31, 3, 0, 300.00),
    (31, 7, 1, NULL)
) AS s (RoomTypeId, AmenityId, IsComplimentary, ExtraCharge)
ON t.RoomTypeId = s.RoomTypeId AND t.AmenityId = s.AmenityId
WHEN NOT MATCHED BY TARGET THEN
    INSERT (RoomTypeId, AmenityId, IsComplimentary, ExtraCharge)
    VALUES (s.RoomTypeId, s.AmenityId, s.IsComplimentary, s.ExtraCharge);
GO

/* ---------- Копія рейтингу з Reviews (імітація події HotelRatingRecalculated) ---------- */
UPDATE dbo.Hotels SET AverageRating = 4.50, ReviewsCount = 2 WHERE Id = 1 AND (AverageRating IS NULL OR AverageRating <> 4.50);
UPDATE dbo.Hotels SET AverageRating = 5.00, ReviewsCount = 1 WHERE Id = 2 AND (AverageRating IS NULL OR AverageRating <> 5.00);
UPDATE dbo.Hotels SET AverageRating = 3.00, ReviewsCount = 1 WHERE Id = 3 AND (AverageRating IS NULL OR AverageRating <> 3.00);
GO

SELECT N'Hotels' AS [Table], COUNT(*) AS [Rows] FROM dbo.Hotels
UNION ALL SELECT N'HotelDetails',      COUNT(*) FROM dbo.HotelDetails
UNION ALL SELECT N'RoomTypes',         COUNT(*) FROM dbo.RoomTypes
UNION ALL SELECT N'Rooms',             COUNT(*) FROM dbo.Rooms
UNION ALL SELECT N'Amenities',         COUNT(*) FROM dbo.Amenities
UNION ALL SELECT N'RoomTypeAmenities', COUNT(*) FROM dbo.RoomTypeAmenities;
GO
