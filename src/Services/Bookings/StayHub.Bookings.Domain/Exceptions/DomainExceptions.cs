namespace StayHub.Bookings.Domain.Exceptions;

/// <summary>Базовий доменний виняток. Повідомлення безпечне для показу клієнту.</summary>
public abstract class DomainException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Ресурс не знайдено → HTTP 404.</summary>
public sealed class NotFoundException(string message, Exception? inner = null) : DomainException(message, inner);

/// <summary>Доступ до чужого ресурсу (claims користувача в бізнес-логіці) → HTTP 403.</summary>
public sealed class ForbiddenException(string message) : DomainException(message);

/// <summary>Порушення бізнес-правила / недопустимий стан → HTTP 409.</summary>
public class BusinessConflictException(string message, Exception? inner = null) : DomainException(message, inner);

/// <summary>Конфлікт оптимістичної конкурентності (RowVersion) → HTTP 409.</summary>
public sealed class ConcurrencyException(string message, Exception? inner = null) : BusinessConflictException(message, inner);

/// <summary>Некоректні вхідні дані на рівні бізнес-правил → HTTP 400.</summary>
public sealed class ValidationException : DomainException
{
    public ValidationException(string message) : base(message)
        => Errors = new Dictionary<string, string[]>();

    public ValidationException(string field, string error) : base(error)
        => Errors = new Dictionary<string, string[]> { [field] = [error] };

    public ValidationException(string message, Exception inner) : base(message, inner)
        => Errors = new Dictionary<string, string[]>();

    public IReadOnlyDictionary<string, string[]> Errors { get; }
}
