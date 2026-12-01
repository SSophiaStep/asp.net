/* =====================================================================
   Проєкт №1 — StayHub.Booking
   Крок 3. Збережувані процедури (6 шт.) — використовуються DAL у Лаб. 02

   1. dbo.usp_Guest_Upsert          — CRUD: створення/оновлення гостя (find-or-create за Email)
   2. dbo.usp_Booking_Create        — бізнес-операція: створення бронювання в транзакції
                                      (перевірка доступності номерів + знімок ціни/назви)
   3. dbo.usp_Booking_GetById       — CRUD: читання агрегату (4 набори результатів)
   4. dbo.usp_Booking_ChangeStatus  — ТРАНЗАКЦІЙНА зміна статусу з перевіркою переходу
                                      та оптимістичною конкурентністю (RowVersion)
   5. dbo.usp_Payment_Add           — бізнес-операція: оплата, автоматичний перехід у Paid
   6. dbo.usp_Booking_SoftDelete    — CRUD: м'яке видалення (IsDeleted = 1)

   Керовані помилки (THROW, номери 50001–50099):
     50001 Booking not found              50002 Unknown status
     50003 Invalid status transition      50004 Booking is not fully paid
     50005 Concurrency conflict           50006 Guest not found
     50007 Invalid dates                  50008 Room not found / inactive
     50009 Room is not available          50010 Capacity exceeded
     50011 Payment not allowed            50012 Payment exceeds amount due
     50013 Delete not allowed             50014 Invalid input
   ===================================================================== */
USE StayHub_Booking;
GO
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

/* ---------------------------------------------------------------------
   1. usp_Guest_Upsert — створює гостя або оновлює існуючого (ключ — Email)
   --------------------------------------------------------------------- */
CREATE OR ALTER PROCEDURE dbo.usp_Guest_Upsert
    @Email     NVARCHAR(256),
    @FullName  NVARCHAR(200),
    @Phone     NVARCHAR(30)  = NULL,
    @Country   CHAR(2)       = 'UA',
    @User      NVARCHAR(100) = NULL,
    @GuestId   BIGINT        = NULL OUTPUT
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;

    IF @Email IS NULL OR LTRIM(RTRIM(@Email)) = N''
        THROW 50014, N'Email is required', 1;

    SET @Email = LOWER(LTRIM(RTRIM(@Email)));
    SET @GuestId = NULL;   -- OUTPUT-параметр може прийти із значенням від попереднього виклику

    BEGIN TRY
        BEGIN TRANSACTION;

        SELECT @GuestId = Id
        FROM dbo.Guests WITH (UPDLOCK, HOLDLOCK)   -- захист від гонки двох одночасних upsert
        WHERE Email = @Email;

        IF @GuestId IS NULL
        BEGIN
            INSERT INTO dbo.Guests (Email, FullName, Phone, Country, CreatedBy)
            VALUES (@Email, @FullName, @Phone, ISNULL(@Country, 'UA'), @User);

            SET @GuestId = CONVERT(BIGINT, SCOPE_IDENTITY());
        END
        ELSE
        BEGIN
            UPDATE dbo.Guests
            SET FullName  = @FullName,
                Phone     = @Phone,
                Country   = ISNULL(@Country, Country),
                IsDeleted = 0,
                UpdatedAt = SYSUTCDATETIME(),
                UpdatedBy = @User
            WHERE Id = @GuestId;
        END

        COMMIT TRANSACTION;
    END TRY
    BEGIN CATCH
        IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
        THROW;
    END CATCH

    SELECT Id, Email, FullName, Phone, Country, CreatedAt, UpdatedAt, RowVersion
    FROM dbo.Guests
    WHERE Id = @GuestId;
END
GO

/* ---------------------------------------------------------------------
   2. usp_Booking_Create — створення бронювання (агрегат Booking + Details + Rooms)
      @RoomIds — JSON-масив Id номерів, напр. N'[101, 102]'
      Знімок HotelName/RoomNumber/RoomTypeName/PricePerNight копіюється з Rooms.
   --------------------------------------------------------------------- */
CREATE OR ALTER PROCEDURE dbo.usp_Booking_Create
    @GuestId         BIGINT,
    @CheckInDate     DATE,
    @CheckOutDate    DATE,
    @RoomIds         NVARCHAR(MAX),
    @AdultsCount     TINYINT        = 1,
    @ChildrenCount   TINYINT        = 0,
    @SpecialRequests NVARCHAR(1000) = NULL,
    @ContactPhone    NVARCHAR(30)   = NULL,
    @BookingNumber   NVARCHAR(20)   = NULL,
    @CreatedBy       NVARCHAR(100)  = NULL,
    @BookingId       BIGINT         = NULL OUTPUT
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;

    DECLARE @Nights INT = DATEDIFF(DAY, @CheckInDate, @CheckOutDate);
    SET @BookingId = NULL;

    IF @CheckInDate IS NULL OR @CheckOutDate IS NULL OR @Nights <= 0
        THROW 50007, N'Check-out date must be later than check-in date', 1;

    IF @RoomIds IS NULL OR ISJSON(@RoomIds) = 0
        THROW 50014, N'@RoomIds must be a JSON array, e.g. [101,102]', 1;

    DECLARE @Rooms TABLE (RoomId BIGINT PRIMARY KEY);
    INSERT INTO @Rooms (RoomId)
    SELECT DISTINCT TRY_CONVERT(BIGINT, [value])
    FROM OPENJSON(@RoomIds)
    WHERE TRY_CONVERT(BIGINT, [value]) IS NOT NULL;

    IF NOT EXISTS (SELECT 1 FROM @Rooms)
        THROW 50014, N'At least one room is required', 1;

    BEGIN TRY
        BEGIN TRANSACTION;

        IF NOT EXISTS (SELECT 1 FROM dbo.Guests WHERE Id = @GuestId AND IsDeleted = 0)
            THROW 50006, N'Guest not found', 1;

        -- усі номери існують і активні
        IF EXISTS (SELECT 1 FROM @Rooms AS r
                   LEFT JOIN dbo.Rooms AS rm ON rm.Id = r.RoomId AND rm.IsActive = 1
                   WHERE rm.Id IS NULL)
            THROW 50008, N'One or more rooms not found or inactive', 1;

        -- місткість
        IF (SELECT SUM(rm.Capacity) FROM dbo.Rooms AS rm JOIN @Rooms AS r ON r.RoomId = rm.Id)
           < @AdultsCount + @ChildrenCount
            THROW 50010, N'Selected rooms capacity is less than number of guests', 1;

        -- доступність: немає перетину дат з активними бронюваннями цих номерів.
        -- UPDLOCK + HOLDLOCK (серіалізований діапазон) — щоб два паралельні
        -- запити не забронювали той самий номер на ті самі дати.
        IF EXISTS (
            SELECT 1
            FROM dbo.BookingRooms AS br WITH (UPDLOCK, HOLDLOCK)
            JOIN dbo.Bookings     AS b  WITH (UPDLOCK, HOLDLOCK) ON b.Id = br.BookingId
            JOIN @Rooms           AS r  ON r.RoomId = br.RoomId
            WHERE b.IsDeleted = 0
              AND b.Status NOT IN (N'Cancelled', N'CheckedOut')
              AND b.CheckInDate  < @CheckOutDate
              AND b.CheckOutDate > @CheckInDate)
            THROW 50009, N'One or more rooms are not available for the selected dates', 1;

        IF @BookingNumber IS NULL
            SET @BookingNumber = CONCAT(N'BK-', FORMAT(SYSUTCDATETIME(), 'yyMMdd'), N'-',
                                        UPPER(LEFT(REPLACE(CONVERT(NVARCHAR(36), NEWID()), N'-', N''), 6)));

        INSERT INTO dbo.Bookings (BookingNumber, GuestId, CheckInDate, CheckOutDate, Status, CreatedBy)
        VALUES (@BookingNumber, @GuestId, @CheckInDate, @CheckOutDate, N'Pending', @CreatedBy);

        SET @BookingId = CONVERT(BIGINT, SCOPE_IDENTITY());

        INSERT INTO dbo.BookingDetails (BookingId, AdultsCount, ChildrenCount, ContactPhone, SpecialRequests)
        VALUES (@BookingId, @AdultsCount, @ChildrenCount, @ContactPhone, @SpecialRequests);

        -- ЗНІМОК даних Каталогу на момент бронювання
        INSERT INTO dbo.BookingRooms (BookingId, RoomId, HotelName, RoomNumber, RoomTypeName, PricePerNight, Nights)
        SELECT @BookingId, rm.Id, rm.HotelName, rm.RoomNumber, rm.RoomTypeName, rm.PricePerNight, @Nights
        FROM dbo.Rooms AS rm
        JOIN @Rooms AS r ON r.RoomId = rm.Id;

        UPDATE dbo.Bookings
        SET TotalAmount = (SELECT SUM(LineTotal) FROM dbo.BookingRooms WHERE BookingId = @BookingId)
        WHERE Id = @BookingId;

        INSERT INTO dbo.BookingStatusHistory (BookingId, OldStatus, NewStatus, ChangedBy, Reason)
        VALUES (@BookingId, NULL, N'Pending', @CreatedBy, N'Booking created');

        COMMIT TRANSACTION;
    END TRY
    BEGIN CATCH
        IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
        THROW;
    END CATCH

    SELECT Id, BookingNumber, Status, TotalAmount, Currency, RowVersion
    FROM dbo.Bookings
    WHERE Id = @BookingId;
END
GO

/* ---------------------------------------------------------------------
   3. usp_Booking_GetById — читання агрегату
      Набори результатів: (1) бронювання+деталі+гість, (2) номери,
                          (3) історія статусів, (4) платежі
   --------------------------------------------------------------------- */
CREATE OR ALTER PROCEDURE dbo.usp_Booking_GetById
    @BookingId BIGINT
AS
BEGIN
    SET NOCOUNT ON;

    IF NOT EXISTS (SELECT 1 FROM dbo.Bookings WHERE Id = @BookingId AND IsDeleted = 0)
        THROW 50001, N'Booking not found', 1;

    SELECT b.Id, b.BookingNumber, b.Status, b.CheckInDate, b.CheckOutDate,
           b.TotalAmount, b.Currency, b.CreatedAt, b.UpdatedAt, b.RowVersion,
           d.AdultsCount, d.ChildrenCount, d.EstimatedArrivalTime, d.ContactPhone, d.SpecialRequests,
           g.Id AS GuestId, g.FullName AS GuestName, g.Email AS GuestEmail
    FROM dbo.Bookings AS b
    JOIN dbo.Guests AS g ON g.Id = b.GuestId
    LEFT JOIN dbo.BookingDetails AS d ON d.BookingId = b.Id
    WHERE b.Id = @BookingId;

    SELECT RoomId, HotelName, RoomNumber, RoomTypeName, PricePerNight, Nights, Discount, LineTotal
    FROM dbo.BookingRooms
    WHERE BookingId = @BookingId
    ORDER BY HotelName, RoomNumber;

    SELECT OldStatus, NewStatus, ChangedAt, ChangedBy, Reason
    FROM dbo.BookingStatusHistory
    WHERE BookingId = @BookingId
    ORDER BY ChangedAt, Id;

    SELECT Id, Amount, Method, ExternalTransactionId, PaidAt
    FROM dbo.Payments
    WHERE BookingId = @BookingId
    ORDER BY PaidAt, Id;
END
GO

/* ---------------------------------------------------------------------
   4. usp_Booking_ChangeStatus — ТРАНЗАКЦІЙНА зміна статусу
      Допустимі переходи (за зразком eShop OrderStatus):
        Pending   -> Confirmed | Cancelled
        Confirmed -> Paid      | Cancelled
        Paid      -> CheckedIn
        CheckedIn -> CheckedOut
      Cancelled — лише до оплати. Недопустимий перехід -> THROW 50003,
      дані не змінюються. @ExpectedRowVersion — оптимістична конкурентність.
   --------------------------------------------------------------------- */
CREATE OR ALTER PROCEDURE dbo.usp_Booking_ChangeStatus
    @BookingId          BIGINT,
    @NewStatus          NVARCHAR(20),
    @ChangedBy          NVARCHAR(100) = NULL,
    @Reason             NVARCHAR(500) = NULL,
    @ExpectedRowVersion BINARY(8)     = NULL
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;                       -- будь-яка помилка відкочує транзакцію

    DECLARE @Msg NVARCHAR(2048);

    IF @NewStatus NOT IN (N'Pending', N'Confirmed', N'Paid', N'CheckedIn', N'CheckedOut', N'Cancelled')
       OR @NewStatus IS NULL
        THROW 50002, N'Unknown status', 1;

    BEGIN TRY
        BEGIN TRANSACTION;

        DECLARE @Status NVARCHAR(20), @RowVersion BINARY(8), @Total DECIMAL(12,2);

        -- UPDLOCK блокує рядок до кінця транзакції
        SELECT @Status = Status, @RowVersion = RowVersion, @Total = TotalAmount
        FROM dbo.Bookings WITH (UPDLOCK, ROWLOCK)
        WHERE Id = @BookingId AND IsDeleted = 0;

        IF @Status IS NULL
            THROW 50001, N'Booking not found', 1;

        IF @ExpectedRowVersion IS NOT NULL AND @ExpectedRowVersion <> @RowVersion
            THROW 50005, N'Concurrency conflict: booking was modified by another user', 1;

        IF NOT (
               (@Status = N'Pending'   AND @NewStatus IN (N'Confirmed', N'Cancelled'))
            OR (@Status = N'Confirmed' AND @NewStatus IN (N'Paid', N'Cancelled'))
            OR (@Status = N'Paid'      AND @NewStatus = N'CheckedIn')
            OR (@Status = N'CheckedIn' AND @NewStatus = N'CheckedOut'))
        BEGIN
            SET @Msg = CONCAT(N'Invalid status transition: ', @Status, N' -> ', @NewStatus);
            THROW 50003, @Msg, 1;
        END

        -- не можна позначити оплаченим, якщо сума платежів менша за вартість
        IF @NewStatus = N'Paid'
           AND ISNULL((SELECT SUM(Amount) FROM dbo.Payments WHERE BookingId = @BookingId), 0) < @Total
            THROW 50004, N'Booking is not fully paid', 1;

        UPDATE dbo.Bookings
        SET Status    = @NewStatus,
            UpdatedAt = SYSUTCDATETIME(),
            UpdatedBy = @ChangedBy
        WHERE Id = @BookingId;

        INSERT INTO dbo.BookingStatusHistory (BookingId, OldStatus, NewStatus, ChangedBy, Reason)
        VALUES (@BookingId, @Status, @NewStatus, @ChangedBy, @Reason);

        COMMIT TRANSACTION;
    END TRY
    BEGIN CATCH
        IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
        THROW;
    END CATCH

    SELECT Id, BookingNumber, Status, UpdatedAt, RowVersion
    FROM dbo.Bookings
    WHERE Id = @BookingId;
END
GO

/* ---------------------------------------------------------------------
   5. usp_Payment_Add — додати платіж; оплата дозволена лише в статусі Confirmed.
      Якщо бронювання сплачено повністю — статус автоматично стає Paid.
   --------------------------------------------------------------------- */
CREATE OR ALTER PROCEDURE dbo.usp_Payment_Add
    @BookingId             BIGINT,
    @Amount                DECIMAL(12,2),
    @Method                NVARCHAR(20),
    @ExternalTransactionId NVARCHAR(100) = NULL,
    @CreatedBy             NVARCHAR(100) = NULL,
    @PaymentId             BIGINT        = NULL OUTPUT
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;

    DECLARE @Msg NVARCHAR(2048);
    SET @PaymentId = NULL;

    IF @Amount IS NULL OR @Amount <= 0
        THROW 50014, N'Amount must be positive', 1;

    BEGIN TRY
        BEGIN TRANSACTION;

        DECLARE @Status NVARCHAR(20), @Total DECIMAL(12,2), @Paid DECIMAL(12,2);

        SELECT @Status = Status, @Total = TotalAmount
        FROM dbo.Bookings WITH (UPDLOCK, ROWLOCK)
        WHERE Id = @BookingId AND IsDeleted = 0;

        IF @Status IS NULL
            THROW 50001, N'Booking not found', 1;

        IF @Status <> N'Confirmed'
        BEGIN
            SET @Msg = CONCAT(N'Payment is allowed only for Confirmed booking (current: ', @Status, N')');
            THROW 50011, @Msg, 1;
        END

        -- ідемпотентність: повторний колбек з тим самим ExternalTransactionId
        IF @ExternalTransactionId IS NOT NULL
           AND EXISTS (SELECT 1 FROM dbo.Payments WHERE ExternalTransactionId = @ExternalTransactionId)
            THROW 50011, N'Payment with this ExternalTransactionId already exists', 1;

        SELECT @Paid = ISNULL(SUM(Amount), 0) FROM dbo.Payments WHERE BookingId = @BookingId;

        IF @Paid + @Amount > @Total
        BEGIN
            SET @Msg = CONCAT(N'Payment exceeds amount due (due: ', @Total - @Paid, N')');
            THROW 50012, @Msg, 1;
        END

        INSERT INTO dbo.Payments (BookingId, Amount, Method, ExternalTransactionId, CreatedBy)
        VALUES (@BookingId, @Amount, @Method, @ExternalTransactionId, @CreatedBy);

        SET @PaymentId = CONVERT(BIGINT, SCOPE_IDENTITY());

        IF @Paid + @Amount = @Total
        BEGIN
            UPDATE dbo.Bookings
            SET Status = N'Paid', UpdatedAt = SYSUTCDATETIME(), UpdatedBy = @CreatedBy
            WHERE Id = @BookingId;

            INSERT INTO dbo.BookingStatusHistory (BookingId, OldStatus, NewStatus, ChangedBy, Reason)
            VALUES (@BookingId, N'Confirmed', N'Paid', @CreatedBy, N'Fully paid');
        END

        COMMIT TRANSACTION;
    END TRY
    BEGIN CATCH
        IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
        THROW;
    END CATCH

    SELECT b.Id AS BookingId, b.Status, b.TotalAmount,
           (SELECT SUM(Amount) FROM dbo.Payments WHERE BookingId = b.Id) AS PaidAmount,
           @PaymentId AS PaymentId
    FROM dbo.Bookings AS b
    WHERE b.Id = @BookingId;
END
GO

/* ---------------------------------------------------------------------
   6. usp_Booking_SoftDelete — м'яке видалення (лише Cancelled або CheckedOut)
   --------------------------------------------------------------------- */
CREATE OR ALTER PROCEDURE dbo.usp_Booking_SoftDelete
    @BookingId BIGINT,
    @DeletedBy NVARCHAR(100) = NULL
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;

    DECLARE @Msg NVARCHAR(2048);

    BEGIN TRY
        BEGIN TRANSACTION;

        DECLARE @Status NVARCHAR(20);

        SELECT @Status = Status
        FROM dbo.Bookings WITH (UPDLOCK, ROWLOCK)
        WHERE Id = @BookingId AND IsDeleted = 0;

        IF @Status IS NULL
            THROW 50001, N'Booking not found', 1;

        IF @Status NOT IN (N'Cancelled', N'CheckedOut')
        BEGIN
            SET @Msg = CONCAT(N'Only Cancelled or CheckedOut booking can be deleted (current: ', @Status, N')');
            THROW 50013, @Msg, 1;
        END

        UPDATE dbo.Bookings
        SET IsDeleted = 1, UpdatedAt = SYSUTCDATETIME(), UpdatedBy = @DeletedBy
        WHERE Id = @BookingId;

        COMMIT TRANSACTION;
    END TRY
    BEGIN CATCH
        IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
        THROW;
    END CATCH

    SELECT @BookingId AS BookingId, CAST(1 AS BIT) AS IsDeleted;
END
GO
