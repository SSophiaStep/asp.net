/* =====================================================================
   Проєкт №1 — StayHub.Booking
   Крок 6. Запити перевірки: CRUD, пошук, пагінація, транзакційні сценарії,
           самоперевірка з методички. Запускати ПІСЛЯ seed.sql.
   Скрипт нічого не залишає після себе (тестові зміни відкочуються).
   ===================================================================== */
USE StayHub_Booking;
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

PRINT N'=== 1. Самоперевірка: FOREIGN KEY лише всередині цієї БД ===';
SELECT fk.name                                   AS ForeignKey,
       OBJECT_NAME(fk.parent_object_id)          AS FromTable,
       OBJECT_NAME(fk.referenced_object_id)      AS ToTable,
       fk.delete_referential_action_desc         AS OnDelete
FROM sys.foreign_keys AS fk
ORDER BY FromTable;
-- Rooms.HotelId і Rooms.Id посилаються на Каталог логічно — FK на іншу БД відсутні
-- (SQL Server і не дозволяє FK між базами).
GO

PRINT N'=== 2. Самоперевірка: недопустимий перехід статусу -> керована помилка ===';
DECLARE @Paid BIGINT = (SELECT Id FROM dbo.Bookings WHERE BookingNumber = N'BK-SEED-0003'); -- Confirmed, не оплачено
DECLARE @Before NVARCHAR(20) = (SELECT Status FROM dbo.Bookings WHERE Id = @Paid);
BEGIN TRY
    -- «заселити» неоплачене бронювання (аналог «відвантажити неоплачене замовлення»)
    EXEC dbo.usp_Booking_ChangeStatus @BookingId = @Paid, @NewStatus = N'CheckedIn', @ChangedBy = N'test';
    PRINT N'FAIL: transition was executed';
END TRY
BEGIN CATCH
    PRINT CONCAT(N'OK: error ', ERROR_NUMBER(), N' — ', ERROR_MESSAGE());
END CATCH
SELECT BookingNumber, @Before AS StatusBefore, Status AS StatusAfter FROM dbo.Bookings WHERE Id = @Paid;
GO

PRINT N'=== 3. Скасування після оплати заборонено ===';
DECLARE @b BIGINT = (SELECT Id FROM dbo.Bookings WHERE BookingNumber = N'BK-SEED-0001'); -- Paid
BEGIN TRY
    EXEC dbo.usp_Booking_ChangeStatus @BookingId = @b, @NewStatus = N'Cancelled';
    PRINT N'FAIL';
END TRY
BEGIN CATCH
    PRINT CONCAT(N'OK: error ', ERROR_NUMBER(), N' — ', ERROR_MESSAGE());
END CATCH
GO

PRINT N'=== 4. Подвійне бронювання того самого номера на ті самі дати ===';
DECLARE @g BIGINT = (SELECT Id FROM dbo.Guests WHERE Email = N'iryna.bondar@example.com');
BEGIN TRY
    EXEC dbo.usp_Booking_Create @GuestId = @g, @CheckInDate = '2026-12-21', @CheckOutDate = '2026-12-22',
         @RoomIds = N'[101]';   -- номер 101 зайнятий BK-SEED-0001 (20–23.12)
    PRINT N'FAIL';
END TRY
BEGIN CATCH
    PRINT CONCAT(N'OK: error ', ERROR_NUMBER(), N' — ', ERROR_MESSAGE());
END CATCH
GO

PRINT N'=== 5. Оптимістична конкурентність (RowVersion) ===';
BEGIN TRANSACTION;   -- усе відкотимо в кінці
    DECLARE @b BIGINT = (SELECT Id FROM dbo.Bookings WHERE BookingNumber = N'BK-SEED-0002');
    DECLARE @rv BINARY(8) = (SELECT RowVersion FROM dbo.Bookings WHERE Id = @b);  -- «користувач А» прочитав
    UPDATE dbo.Bookings SET UpdatedAt = SYSUTCDATETIME(), UpdatedBy = N'user B' WHERE Id = @b; -- «користувач Б» змінив
    BEGIN TRY
        EXEC dbo.usp_Booking_ChangeStatus @BookingId = @b, @NewStatus = N'Confirmed',
             @ChangedBy = N'user A', @ExpectedRowVersion = @rv;
        PRINT N'FAIL';
    END TRY
    BEGIN CATCH
        PRINT CONCAT(N'OK: error ', ERROR_NUMBER(), N' — ', ERROR_MESSAGE());
    END CATCH
IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
GO

PRINT N'=== 6. CRUD (у транзакції з відкатом) ===';
BEGIN TRANSACTION;
    DECLARE @g BIGINT, @b BIGINT, @p BIGINT;
    -- Create
    EXEC dbo.usp_Guest_Upsert @Email = N'Test.User@Example.com', @FullName = N'Test User', @GuestId = @g OUTPUT;
    EXEC dbo.usp_Booking_Create @GuestId = @g, @CheckInDate = '2027-02-01', @CheckOutDate = '2027-02-03',
         @RoomIds = N'[302]', @BookingId = @b OUTPUT;
    -- Read
    EXEC dbo.usp_Booking_GetById @BookingId = @b;
    -- Update
    EXEC dbo.usp_Guest_Upsert @Email = N'test.user@example.com', @FullName = N'Test User Updated', @GuestId = @g OUTPUT;
    EXEC dbo.usp_Booking_ChangeStatus @BookingId = @b, @NewStatus = N'Confirmed';
    EXEC dbo.usp_Payment_Add @BookingId = @b, @Amount = 5200.00, @Method = N'Card', @PaymentId = @p OUTPUT; -- -> Paid
    -- Delete (soft) дозволено лише для Cancelled/CheckedOut
    BEGIN TRY
        EXEC dbo.usp_Booking_SoftDelete @BookingId = @b;
        PRINT N'FAIL';
    END TRY
    BEGIN CATCH
        PRINT CONCAT(N'OK: error ', ERROR_NUMBER(), N' — ', ERROR_MESSAGE());
    END CATCH
IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
GO

PRINT N'=== 7. Обмеження CHECK / UNIQUE ===';
BEGIN TRY
    INSERT INTO dbo.Bookings (BookingNumber, GuestId, CheckInDate, CheckOutDate)
    VALUES (N'BK-BAD', 1, '2027-01-05', '2027-01-01');   -- CK_Bookings_Dates
    PRINT N'FAIL';
END TRY
BEGIN CATCH PRINT CONCAT(N'OK: ', ERROR_MESSAGE()); END CATCH;
BEGIN TRY
    INSERT INTO dbo.Guests (Email, FullName) VALUES (N'olena.koval@example.com', N'Duplicate');  -- UQ_Guests_Email
    PRINT N'FAIL';
END TRY
BEGIN CATCH PRINT CONCAT(N'OK: ', ERROR_MESSAGE()); END CATCH;
GO

PRINT N'=== 8. Пошук: гості за частиною імені/email ===';
DECLARE @q NVARCHAR(100) = N'%ол%';
SELECT Id, FullName, Email FROM dbo.Guests
WHERE IsDeleted = 0 AND (FullName LIKE @q OR Email LIKE @q)
ORDER BY FullName;
GO

PRINT N'=== 9. Пагінація: OFFSET/FETCH (сторінка 1, розмір 2) і keyset ===';
DECLARE @Page INT = 1, @Size INT = 2;
SELECT Id, BookingNumber, CheckInDate, Status
FROM dbo.Bookings
WHERE IsDeleted = 0
ORDER BY CheckInDate, Id
OFFSET (@Page - 1) * @Size ROWS FETCH NEXT @Size ROWS ONLY;

-- keyset-пагінація (стабільна на великих таблицях, використовує IX_Bookings_CheckInDate)
DECLARE @LastDate DATE = '2026-12-20', @LastId BIGINT = 0;
SELECT TOP (2) Id, BookingNumber, CheckInDate, Status
FROM dbo.Bookings
WHERE IsDeleted = 0
  AND (CheckInDate > @LastDate OR (CheckInDate = @LastDate AND Id > @LastId))
ORDER BY CheckInDate, Id;
GO

PRINT N'=== 10. Читання денормалізованого представлення ===';
SELECT * FROM dbo.vw_BookingSummary ORDER BY CheckInDate;
GO

PRINT N'=== 11. Перелік індексів ===';
SELECT OBJECT_NAME(i.object_id) AS [Table], i.name AS [Index], i.type_desc, i.is_unique, i.has_filter, i.filter_definition
FROM sys.indexes AS i
JOIN sys.tables  AS t ON t.object_id = i.object_id
WHERE i.name IS NOT NULL
ORDER BY [Table], [Index];
GO
