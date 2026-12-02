namespace StayHub.Catalog.Domain.Exceptions;

/// <summary>
/// Порушення інваріанта самої сутності (ціна ≤ 0, дубль типу номера в готелі…) → HTTP 409.
/// Повідомлення безпечне для показу клієнту.
/// </summary>
public class DomainException(string message) : Exception(message);

/// <summary>Сутність не знайдено → HTTP 404.</summary>
public sealed class EntityNotFoundException(string message) : Exception(message)
{
    public static EntityNotFoundException For<T>(object id) => new($"{typeof(T).Name} {id} not found");
}

/// <summary>Конфлікт зі станом БД (унікальність, конкурентна зміна) → HTTP 409.</summary>
public sealed class ConflictException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Некоректні вхідні дані на рівні бізнес-логіки → HTTP 400.</summary>
public sealed class ValidationException : Exception
{
    public ValidationException(string field, string error) : base(error)
        => Errors = new Dictionary<string, string[]> { [field] = [error] };

    public ValidationException(IDictionary<string, string[]> errors) : base("One or more validation errors occurred")
        => Errors = new Dictionary<string, string[]>(errors);

    public IReadOnlyDictionary<string, string[]> Errors { get; }
}
