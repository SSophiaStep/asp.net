/* =====================================================================
   Проєкт №2 — StayHub.Catalog
   Крок 4. Запити перевірки: зв'язки, CRUD, пошук, пагінація, обмеження.
   Запускати ПІСЛЯ seed.sql. Зміни виконуються в транзакції з відкатом.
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
GO

PRINT N'=== 1. FOREIGN KEY лише всередині цієї БД ===';
SELECT fk.name AS ForeignKey,
       OBJECT_NAME(fk.parent_object_id)     AS FromTable,
       OBJECT_NAME(fk.referenced_object_id) AS ToTable,
       fk.delete_referential_action_desc    AS OnDelete
FROM sys.foreign_keys AS fk
ORDER BY FromTable;
GO

PRINT N'=== 2. 1:1 Hotels <-> HotelDetails ===';
SELECT h.Id, h.Name, d.CheckInTime, d.CheckOutTime, d.Phone
FROM dbo.Hotels AS h JOIN dbo.HotelDetails AS d ON d.HotelId = h.Id;
GO

PRINT N'=== 3. 1:N Hotels -> RoomTypes -> Rooms ===';
SELECT h.Name AS Hotel, rt.Name AS RoomType, rt.BasePrice, r.Id AS RoomId, r.RoomNumber
FROM dbo.Hotels AS h
JOIN dbo.RoomTypes AS rt ON rt.HotelId = h.Id
JOIN dbo.Rooms     AS r  ON r.RoomTypeId = rt.Id
ORDER BY h.Id, rt.Id, r.RoomNumber;
GO

PRINT N'=== 4. M:N RoomTypes <-> Amenities (з власними полями) ===';
SELECT rt.Name AS RoomType, a.Name AS Amenity, rta.IsComplimentary, rta.ExtraCharge, rta.AddedAt
FROM dbo.RoomTypeAmenities AS rta
JOIN dbo.RoomTypes AS rt ON rt.Id = rta.RoomTypeId
JOIN dbo.Amenities AS a  ON a.Id  = rta.AmenityId
ORDER BY rt.Id, a.Id;
GO

PRINT N'=== 5. Пошук: готелі у місті, від 4*, з Wi-Fi і бюджетом до 3000 ===';
SELECT DISTINCT h.Id, h.Name, h.City, h.StarRating, rt.Name AS RoomType, rt.BasePrice
FROM dbo.Hotels AS h
JOIN dbo.RoomTypes AS rt ON rt.HotelId = h.Id AND rt.IsDeleted = 0
JOIN dbo.RoomTypeAmenities AS rta ON rta.RoomTypeId = rt.Id
JOIN dbo.Amenities AS a ON a.Id = rta.AmenityId AND a.Code = 'wifi'
WHERE h.IsDeleted = 0 AND h.IsPublished = 1
  AND h.StarRating >= 4
  AND rt.BasePrice <= 3000
ORDER BY rt.BasePrice;
GO

PRINT N'=== 6. Пагінація каталогу (сторінка 1, розмір 2) ===';
DECLARE @Page INT = 1, @Size INT = 2;
SELECT * FROM dbo.vw_HotelCatalog
ORDER BY AverageRating DESC, Id
OFFSET (@Page - 1) * @Size ROWS FETCH NEXT @Size ROWS ONLY;
GO

PRINT N'=== 7. CRUD + обмеження (з відкатом) ===';
BEGIN TRANSACTION;
    DECLARE @h BIGINT;
    INSERT INTO dbo.Hotels (Name, Slug, City, Address, StarRating, CreatedBy)
    VALUES (N'Test Hotel', N'test-hotel', N'Київ', N'вул. Тестова, 1', 3, N'test');
    SET @h = SCOPE_IDENTITY();
    INSERT INTO dbo.HotelDetails (HotelId) VALUES (@h);                    -- DEFAULT для часу заїзду/виїзду
    UPDATE dbo.Hotels SET StarRating = 4, UpdatedAt = SYSUTCDATETIME() WHERE Id = @h;
    SELECT * FROM dbo.Hotels WHERE Id = @h;
    UPDATE dbo.Hotels SET IsDeleted = 1 WHERE Id = @h;                     -- soft delete

    BEGIN TRY  -- CHECK: ціна має бути > 0
        INSERT INTO dbo.RoomTypes (HotelId, Name, Capacity, BasePrice) VALUES (@h, N'Bad', 2, -10);
        PRINT N'FAIL';
    END TRY BEGIN CATCH PRINT CONCAT(N'OK: ', ERROR_MESSAGE()); END CATCH;

    BEGIN TRY  -- складений FK: тип номера іншого готелю
        INSERT INTO dbo.Rooms (HotelId, RoomTypeId, RoomNumber) VALUES (@h, 11, N'999');
        PRINT N'FAIL';
    END TRY BEGIN CATCH PRINT CONCAT(N'OK: ', ERROR_MESSAGE()); END CATCH;

    BEGIN TRY  -- CHECK: платна зручність без суми
        INSERT INTO dbo.RoomTypeAmenities (RoomTypeId, AmenityId, IsComplimentary) VALUES (22, 6, 0);
        PRINT N'FAIL';
    END TRY BEGIN CATCH PRINT CONCAT(N'OK: ', ERROR_MESSAGE()); END CATCH;

    BEGIN TRY  -- UNIQUE Slug
        INSERT INTO dbo.Hotels (Name, Slug, City, Address, StarRating) VALUES (N'Dup', N'lviv-old-town-inn', N'Львів', N'-', 3);
        PRINT N'FAIL';
    END TRY BEGIN CATCH PRINT CONCAT(N'OK: ', ERROR_MESSAGE()); END CATCH;
IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
GO

PRINT N'=== 8. Версія схеми ===';
SELECT * FROM dbo.SchemaVersions ORDER BY Version;
GO
