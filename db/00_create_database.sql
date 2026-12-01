/* =====================================================================
   Проєкт №1 — StayHub.Booking (контекст «Бронювання»)
   Крок 1. Створення бази даних (ідемпотентно)
   СУБД: SQL Server 2019+ (OPENJSON, CREATE OR ALTER)
   ===================================================================== */
IF DB_ID(N'StayHub_Booking') IS NULL
BEGIN
    CREATE DATABASE StayHub_Booking;
END
GO

ALTER DATABASE StayHub_Booking SET READ_COMMITTED_SNAPSHOT ON WITH ROLLBACK IMMEDIATE;
GO
