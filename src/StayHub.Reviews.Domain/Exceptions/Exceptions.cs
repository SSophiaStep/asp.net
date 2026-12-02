namespace StayHub.Reviews.Domain.Exceptions;

/// <summary>Порушення бізнес-правила сутності або Value Object → HTTP 400.</summary>
public class DomainException(string message) : Exception(message);

/// <summary>Документ не знайдено → HTTP 404.</summary>
public sealed class NotFoundException(string message) : Exception(message)
{
    public static NotFoundException For(string entity, object id) => new($"{entity} {id} not found");
}

/// <summary>Конфлікт стану: інша версія документа, дублікат → HTTP 409.</summary>
public sealed class ConflictException(string message) : Exception(message);
