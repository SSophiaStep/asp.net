/* =====================================================================
   Проєкт №2 — StayHub.Catalog
   Міграція V002: приклад еволюції схеми (додати сайт готелю).
   Ідемпотентна: перевіряє журнал dbo.SchemaVersions.
   У Лаб. 03 аналогічні зміни робитимуться через EF Core:
     dotnet ef migrations add AddHotelWebsite
     dotnet ef database update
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
IF NOT EXISTS (SELECT 1 FROM dbo.SchemaVersions WHERE Version = N'V002')
BEGIN
    BEGIN TRANSACTION;

    IF COL_LENGTH(N'dbo.HotelDetails', N'Website') IS NULL
        ALTER TABLE dbo.HotelDetails ADD Website NVARCHAR(300) NULL;

    INSERT INTO dbo.SchemaVersions (Version, Description)
    VALUES (N'V002', N'HotelDetails.Website added');

    COMMIT TRANSACTION;
END
GO
