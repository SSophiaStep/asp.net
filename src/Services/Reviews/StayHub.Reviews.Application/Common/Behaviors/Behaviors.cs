using System.Diagnostics;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;

namespace StayHub.Reviews.Application.Common.Behaviors;

// Порядок у pipeline (DependencyInjection.cs): Logging → UnhandledException → Validation → Performance → Handler.
// Кожна команда й кожен запит проходять через ці «обгортки» — як middleware, тільки на рівні MediatR.

/// <summary>1. Структуроване логування кожного запиту: початок, тривалість, завершення.</summary>
public sealed class LoggingBehavior<TRequest, TResponse>(ILogger<LoggingBehavior<TRequest, TResponse>> logger)
    : IPipelineBehavior<TRequest, TResponse> where TRequest : notnull
{
    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken ct)
    {
        var name = typeof(TRequest).Name;
        logger.LogInformation("MediatR → {RequestName} {@Request}", name, request);
        var sw = Stopwatch.StartNew();
        try
        {
            var response = await next();
            logger.LogInformation("MediatR ✓ {RequestName} handled in {ElapsedMs} ms", name, sw.ElapsedMilliseconds);
            return response;
        }
        catch (Exception ex)
        {
            logger.LogInformation("MediatR ✗ {RequestName} failed in {ElapsedMs} ms with {ExceptionType}; handler result not produced",
                name, sw.ElapsedMilliseconds, ex.GetType().Name);
            throw;
        }
    }
}

/// <summary>
/// 2. Централізоване логування НЕОЧІКУВАНИХ винятків на рівні MediatR (з назвою запиту й даними).
/// Очікувані (валідація, домен, 404, 409) лише прокидаються далі — їх перетворює на HTTP глобальний обробник.
/// </summary>
public sealed class UnhandledExceptionBehavior<TRequest, TResponse>(ILogger<UnhandledExceptionBehavior<TRequest, TResponse>> logger)
    : IPipelineBehavior<TRequest, TResponse> where TRequest : notnull
{
    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken ct)
    {
        try
        {
            return await next();
        }
        catch (Exception ex) when (!IsExpected(ex))
        {
            logger.LogError(ex, "Unhandled exception for request {RequestName} {@Request}", typeof(TRequest).Name, request);
            throw;
        }
    }

    private static bool IsExpected(Exception ex) => ex is ValidationException or OperationCanceledException
        or Domain.Exceptions.DomainException or Domain.Exceptions.NotFoundException or Domain.Exceptions.ConflictException;
}

/// <summary>
/// 3. Валідація: виконує ВСІ валідатори FluentValidation для запиту, збирає помилки разом
/// і кидає ValidationException — обробник при цьому НЕ викликається.
/// </summary>
public sealed class ValidationBehavior<TRequest, TResponse>(
    IEnumerable<IValidator<TRequest>> validators,
    ILogger<ValidationBehavior<TRequest, TResponse>> logger)
    : IPipelineBehavior<TRequest, TResponse> where TRequest : notnull
{
    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken ct)
    {
        if (!validators.Any()) return await next();

        var context = new ValidationContext<TRequest>(request);
        var results = await Task.WhenAll(validators.Select(v => v.ValidateAsync(context, ct)));
        var failures = results.SelectMany(r => r.Errors).Where(f => f is not null).ToList();

        if (failures.Count > 0)
        {
            logger.LogWarning("Validation failed for {RequestName}: {ErrorsCount} error(s) — handler NOT executed. {@Errors}",
                typeof(TRequest).Name, failures.Count, failures.Select(f => new { f.PropertyName, f.ErrorMessage }));
            throw new ValidationException(failures);
        }

        return await next();
    }
}

/// <summary>4. Час виконання обробника (включно з запитами до MongoDB); попередження, якщо &gt; 500 мс.</summary>
public sealed class PerformanceBehavior<TRequest, TResponse>(ILogger<PerformanceBehavior<TRequest, TResponse>> logger)
    : IPipelineBehavior<TRequest, TResponse> where TRequest : notnull
{
    public const int SlowThresholdMs = 500;

    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var response = await next();
        sw.Stop();

        if (sw.ElapsedMilliseconds > SlowThresholdMs)
            logger.LogWarning("Slow request {RequestName}: {ElapsedMs} ms (threshold {ThresholdMs} ms) {@Request}",
                typeof(TRequest).Name, sw.ElapsedMilliseconds, SlowThresholdMs, request);
        return response;
    }
}

/// <summary>
/// 0. Лаб. 05: span OpenTelemetry на кожну команду/запит (ActivitySource "StayHub.Reviews").
/// У trace видно, яка бізнес-операція виконувалась і чи завершилась вона помилкою.
/// </summary>
public sealed class TracingBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    public static readonly ActivitySource Source = new("StayHub.Reviews");

    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken ct)
    {
        var name = typeof(TRequest).Name;
        using var activity = Source.StartActivity(name.EndsWith("Command") ? $"Command {name}" : $"Query {name}");
        activity?.SetTag("mediatr.request", name);
        try
        {
            return await next();
        }
        catch (Exception ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            throw;
        }
    }
}
