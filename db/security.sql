/* =====================================================================
   Проєкт №1 — StayHub.Booking
   Крок 5 (необов'язковий). Принцип «найменших привілеїв»:
   окремий логін застосунку з доступом ЛИШЕ до своєї БД і лише через процедури.

   Запуск (SQLCMD mode, пароль не зберігається в репозиторії):
     sqlcmd -S localhost -U sa -P <sa_password> -C -i security.sql -v AppPassword="<strong_password>"
   У SSMS: Query -> SQLCMD Mode, потім :setvar AppPassword "<strong_password>"
   ===================================================================== */
USE master;
GO
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;   -- потрібно для фільтрованих індексів і обчислюваних колонок
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
GO
IF NOT EXISTS (SELECT 1 FROM sys.server_principals WHERE name = N'stayhub_booking_app')
    CREATE LOGIN stayhub_booking_app
        WITH PASSWORD = N'$(AppPassword)',
             DEFAULT_DATABASE = StayHub_Booking,
             CHECK_POLICY = ON;
GO

USE StayHub_Booking;
GO
IF NOT EXISTS (SELECT 1 FROM sys.database_principals WHERE name = N'stayhub_booking_app')
    CREATE USER stayhub_booking_app FOR LOGIN stayhub_booking_app WITH DEFAULT_SCHEMA = dbo;
GO
IF NOT EXISTS (SELECT 1 FROM sys.database_principals WHERE name = N'booking_app_role' AND type = 'R')
    CREATE ROLE booking_app_role;
GO
-- Запис — тільки через збережувані процедури (бізнес-правила в одному місці)
GRANT EXECUTE ON SCHEMA::dbo TO booking_app_role;
-- Читання — таблиці та представлення (Dapper-запити у Лаб. 02)
GRANT SELECT  ON SCHEMA::dbo TO booking_app_role;
-- Синхронізація локальної копії Каталогу (обробник подій)
GRANT INSERT, UPDATE ON dbo.Rooms TO booking_app_role;
-- Пряме видалення заборонене: використовується soft delete
DENY  DELETE  ON SCHEMA::dbo TO booking_app_role;
GO
IF IS_ROLEMEMBER(N'booking_app_role', N'stayhub_booking_app') = 0
    ALTER ROLE booking_app_role ADD MEMBER stayhub_booking_app;
GO
