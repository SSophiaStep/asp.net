/* =====================================================================
   Проєкт №1 — StayHub.Booking
   Крок 4. Тестові дані (ідемпотентно: повторний запуск НЕ створює дублікатів)
     - Rooms     : MERGE за Id (локальна копія Каталогу — ті самі Id, що в StayHub_Catalog)
     - Guests    : find-or-create за Email (usp_Guest_Upsert)
     - Bookings  : IF NOT EXISTS за BookingNumber, далі — бізнес-процедури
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
SET XACT_ABORT ON;
GO

/* ---------- Rooms: копія довідника Каталогу (імітація подій RoomCreated) ---------- */
MERGE dbo.Rooms AS t
USING (VALUES
    (CAST(101 AS BIGINT), CAST(1 AS BIGINT), N'Готель «Буковина»',    N'101', N'Standard Double', CAST(2 AS TINYINT), CAST(1800.00 AS DECIMAL(10,2))),
    (102, 1, N'Готель «Буковина»',    N'102', N'Standard Double', 2, 1800.00),
    (103, 1, N'Готель «Буковина»',    N'201', N'Deluxe',          3, 2900.00),
    (201, 2, N'Карпатські Зорі',      N'A1',  N'Family Chalet',   4, 3500.00),
    (202, 2, N'Карпатські Зорі',      N'B2',  N'Standard',        2, 1600.00),
    (301, 3, N'Lviv Old Town Inn',    N'12',  N'Superior King',   2, 2600.00),
    (302, 3, N'Lviv Old Town Inn',    N'14',  N'Superior King',   2, 2600.00)
) AS s (Id, HotelId, HotelName, RoomNumber, RoomTypeName, Capacity, PricePerNight)
ON t.Id = s.Id
WHEN MATCHED AND (t.HotelName <> s.HotelName OR t.PricePerNight <> s.PricePerNight
                  OR t.RoomTypeName <> s.RoomTypeName OR t.Capacity <> s.Capacity OR t.RoomNumber <> s.RoomNumber) THEN
    UPDATE SET HotelId = s.HotelId, HotelName = s.HotelName, RoomNumber = s.RoomNumber,
               RoomTypeName = s.RoomTypeName, Capacity = s.Capacity,
               PricePerNight = s.PricePerNight, SyncedAt = SYSUTCDATETIME()
WHEN NOT MATCHED BY TARGET THEN
    INSERT (Id, HotelId, HotelName, RoomNumber, RoomTypeName, Capacity, PricePerNight)
    VALUES (s.Id, s.HotelId, s.HotelName, s.RoomNumber, s.RoomTypeName, s.Capacity, s.PricePerNight);
GO

/* ---------- Guests (find-or-create за Email) ---------- */
DECLARE @g BIGINT;
EXEC dbo.usp_Guest_Upsert @Email = N'olena.koval@example.com',  @FullName = N'Олена Коваль',   @Phone = N'+380501112233', @User = N'seed', @GuestId = @g OUTPUT;
EXEC dbo.usp_Guest_Upsert @Email = N'andrii.melnyk@example.com', @FullName = N'Андрій Мельник', @Phone = N'+380671234567', @User = N'seed', @GuestId = @g OUTPUT;
EXEC dbo.usp_Guest_Upsert @Email = N'iryna.bondar@example.com',  @FullName = N'Ірина Бондар',   @Phone = NULL,             @User = N'seed', @GuestId = @g OUTPUT;
EXEC dbo.usp_Guest_Upsert @Email = N'john.smith@example.com',    @FullName = N'John Smith',     @Phone = N'+447700900123', @Country = 'GB', @User = N'seed', @GuestId = @g OUTPUT;
GO

/* ---------- Bookings: типові сценарії життєвого циклу ---------- */
DECLARE @Olena  BIGINT = (SELECT Id FROM dbo.Guests WHERE Email = N'olena.koval@example.com');
DECLARE @Andrii BIGINT = (SELECT Id FROM dbo.Guests WHERE Email = N'andrii.melnyk@example.com');
DECLARE @Iryna  BIGINT = (SELECT Id FROM dbo.Guests WHERE Email = N'iryna.bondar@example.com');
DECLARE @John   BIGINT = (SELECT Id FROM dbo.Guests WHERE Email = N'john.smith@example.com');
DECLARE @b BIGINT, @p BIGINT;

-- 1) Pending -> Confirmed -> оплата повністю (автоматично Paid)
IF NOT EXISTS (SELECT 1 FROM dbo.Bookings WHERE BookingNumber = N'BK-SEED-0001')
BEGIN
    EXEC dbo.usp_Booking_Create @GuestId = @Olena, @CheckInDate = '2026-12-20', @CheckOutDate = '2026-12-23',
         @RoomIds = N'[101]', @AdultsCount = 2, @SpecialRequests = N'Тихий номер, високий поверх',
         @BookingNumber = N'BK-SEED-0001', @CreatedBy = N'seed', @BookingId = @b OUTPUT;
    EXEC dbo.usp_Booking_ChangeStatus @BookingId = @b, @NewStatus = N'Confirmed', @ChangedBy = N'seed';
    EXEC dbo.usp_Payment_Add @BookingId = @b, @Amount = 5400.00, @Method = N'Card',
         @ExternalTransactionId = N'PAY-SEED-0001', @CreatedBy = N'seed', @PaymentId = @p OUTPUT;
END

-- 2) Pending: сімейне бронювання двох номерів (M:N — 2 рядки в BookingRooms)
IF NOT EXISTS (SELECT 1 FROM dbo.Bookings WHERE BookingNumber = N'BK-SEED-0002')
BEGIN
    EXEC dbo.usp_Booking_Create @GuestId = @Andrii, @CheckInDate = '2026-12-28', @CheckOutDate = '2027-01-02',
         @RoomIds = N'[201, 202]', @AdultsCount = 4, @ChildrenCount = 1,
         @SpecialRequests = N'Дитяче ліжечко', @ContactPhone = N'+380671234567',
         @BookingNumber = N'BK-SEED-0002', @CreatedBy = N'seed', @BookingId = @b OUTPUT;
END

-- 3) Confirmed + часткова оплата (передоплата)
IF NOT EXISTS (SELECT 1 FROM dbo.Bookings WHERE BookingNumber = N'BK-SEED-0003')
BEGIN
    EXEC dbo.usp_Booking_Create @GuestId = @Iryna, @CheckInDate = '2026-12-24', @CheckOutDate = '2026-12-27',
         @RoomIds = N'[102]', @AdultsCount = 1,
         @BookingNumber = N'BK-SEED-0003', @CreatedBy = N'seed', @BookingId = @b OUTPUT;
    EXEC dbo.usp_Booking_ChangeStatus @BookingId = @b, @NewStatus = N'Confirmed', @ChangedBy = N'seed';
    EXEC dbo.usp_Payment_Add @BookingId = @b, @Amount = 2000.00, @Method = N'BankTransfer',
         @ExternalTransactionId = N'PAY-SEED-0003', @CreatedBy = N'seed', @PaymentId = @p OUTPUT;
END

-- 4) Pending -> Cancelled (скасування до оплати)
IF NOT EXISTS (SELECT 1 FROM dbo.Bookings WHERE BookingNumber = N'BK-SEED-0004')
BEGIN
    EXEC dbo.usp_Booking_Create @GuestId = @Olena, @CheckInDate = '2027-01-10', @CheckOutDate = '2027-01-12',
         @RoomIds = N'[301]', @AdultsCount = 2,
         @BookingNumber = N'BK-SEED-0004', @CreatedBy = N'seed', @BookingId = @b OUTPUT;
    EXEC dbo.usp_Booking_ChangeStatus @BookingId = @b, @NewStatus = N'Cancelled', @ChangedBy = N'seed',
         @Reason = N'Guest changed travel plans';
END

-- 5) Повний цикл: Pending -> Confirmed -> Paid -> CheckedIn -> CheckedOut
IF NOT EXISTS (SELECT 1 FROM dbo.Bookings WHERE BookingNumber = N'BK-SEED-0005')
BEGIN
    EXEC dbo.usp_Booking_Create @GuestId = @John, @CheckInDate = '2026-11-01', @CheckOutDate = '2026-11-05',
         @RoomIds = N'[103]', @AdultsCount = 2, @ChildrenCount = 1,
         @BookingNumber = N'BK-SEED-0005', @CreatedBy = N'seed', @BookingId = @b OUTPUT;
    EXEC dbo.usp_Booking_ChangeStatus @BookingId = @b, @NewStatus = N'Confirmed',  @ChangedBy = N'seed';
    EXEC dbo.usp_Payment_Add          @BookingId = @b, @Amount = 11600.00, @Method = N'Cash',
                                      @CreatedBy = N'seed', @PaymentId = @p OUTPUT;
    EXEC dbo.usp_Booking_ChangeStatus @BookingId = @b, @NewStatus = N'CheckedIn',  @ChangedBy = N'reception';
    EXEC dbo.usp_Booking_ChangeStatus @BookingId = @b, @NewStatus = N'CheckedOut', @ChangedBy = N'reception';
END
GO

/* ---------- Контроль ---------- */
SELECT N'Guests' AS [Table], COUNT(*) AS [Rows] FROM dbo.Guests
UNION ALL SELECT N'Rooms',                COUNT(*) FROM dbo.Rooms
UNION ALL SELECT N'Bookings',             COUNT(*) FROM dbo.Bookings
UNION ALL SELECT N'BookingDetails',       COUNT(*) FROM dbo.BookingDetails
UNION ALL SELECT N'BookingRooms',         COUNT(*) FROM dbo.BookingRooms
UNION ALL SELECT N'BookingStatusHistory', COUNT(*) FROM dbo.BookingStatusHistory
UNION ALL SELECT N'Payments',             COUNT(*) FROM dbo.Payments;
GO
