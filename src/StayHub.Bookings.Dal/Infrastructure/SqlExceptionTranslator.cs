using Microsoft.Data.SqlClient;
using StayHub.Bookings.Domain.Exceptions;
using StayHub.Bookings.Domain.Models;

namespace StayHub.Bookings.Dal.Infrastructure;

/// <summary>
/// Перетворює помилки SQL Server на доменні винятки. Сирі SQL-повідомлення в API не потрапляють:
/// для керованих помилок процедур (THROW 50001–50014) повідомлення формуємо ми самі в процедурі,
/// для системних помилок (UNIQUE, FK) — підставляємо нейтральний текст.
/// </summary>
public static class SqlExceptionTranslator
{
    public static bool TryTranslate(SqlException ex, out DomainException? domain)
    {
        // Помилок у SqlException може бути кілька (напр. 50009 + 266 «transaction count mismatch»),
        // тому шукаємо першу відому.
        foreach (SqlError error in ex.Errors)
        {
            domain = Translate(error.Number, error.Message, ex);
            if (domain is not null) return true;
        }

        domain = null;
        return false;
    }

    private static DomainException? Translate(int number, string message, SqlException ex) => number switch
    {
        SqlErrorCodes.BookingNotFound or SqlErrorCodes.GuestNotFound or SqlErrorCodes.RoomNotFound
            => new NotFoundException(message, ex),

        SqlErrorCodes.UnknownStatus or SqlErrorCodes.InvalidDates or SqlErrorCodes.CapacityExceeded
            or SqlErrorCodes.InvalidInput
            => new ValidationException(message, ex),

        SqlErrorCodes.ConcurrencyConflict
            => new ConcurrencyException(message, ex),

        SqlErrorCodes.InvalidTransition or SqlErrorCodes.NotFullyPaid or SqlErrorCodes.RoomNotAvailable
            or SqlErrorCodes.PaymentNotAllowed or SqlErrorCodes.PaymentExceedsDue or SqlErrorCodes.DeleteNotAllowed
            => new BusinessConflictException(message, ex),

        SqlErrorCodes.UniqueIndexViolation or SqlErrorCodes.UniqueConstraintViolation
            => new BusinessConflictException("Record with the same key already exists", ex),

        SqlErrorCodes.ForeignKeyViolation
            => new BusinessConflictException("Operation violates a data constraint (FOREIGN KEY / CHECK)", ex),

        _ => null
    };
}
