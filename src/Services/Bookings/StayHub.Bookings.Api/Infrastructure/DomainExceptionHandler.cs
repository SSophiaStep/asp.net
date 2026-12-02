using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using StayHub.Bookings.Domain.Exceptions;

namespace StayHub.Bookings.Api.Infrastructure;

/// <summary>
/// Єдиний глобальний обробник: доменний виняток → HTTP-статус + ProblemDetails (RFC 9457).
/// Завершальна ланка ланцюжка «процедура (THROW 500xx) → DAL → BLL → HTTP».
/// Контролери не містять try/catch.
/// </summary>
public sealed class DomainExceptionHandler(IProblemDetailsService problemDetails, ILogger<DomainExceptionHandler> logger)
    : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext http, Exception ex, CancellationToken ct)
    {
        var (status, title) = ex switch
        {
            NotFoundException => (StatusCodes.Status404NotFound, "Resource not found"),
            ForbiddenException => (StatusCodes.Status403Forbidden, "Forbidden"),
            ConcurrencyException => (StatusCodes.Status409Conflict, "Concurrency conflict"),
            BusinessConflictException => (StatusCodes.Status409Conflict, "Business rule violation"),
            ValidationException => (StatusCodes.Status400BadRequest, "Validation failed"),
            OperationCanceledException when http.RequestAborted.IsCancellationRequested
                => (499, "Client closed request"),
            _ => (StatusCodes.Status500InternalServerError, "Unexpected error")
        };

        if (status >= 500)
            logger.LogError(ex, "Unhandled exception for {Method} {Path}", http.Request.Method, http.Request.Path);
        else
            logger.LogWarning("{ExceptionType}: {Message}", ex.GetType().Name, ex.Message);

        var problem = new ProblemDetails
        {
            Status = status,
            Title = title,
            // для 5xx не показуємо внутрішні деталі; доменні повідомлення безпечні
            Detail = ex is DomainException ? ex.Message : "An unexpected error occurred. Use traceId to find details in logs.",
            Type = status switch
            {
                400 => "https://tools.ietf.org/html/rfc9110#section-15.5.1",
                404 => "https://tools.ietf.org/html/rfc9110#section-15.5.5",
                409 => "https://tools.ietf.org/html/rfc9110#section-15.5.10",
                _ => "https://tools.ietf.org/html/rfc9110#section-15.6.1"
            }
        };

        if (ex is ValidationException { Errors.Count: > 0 } validation)
            problem.Extensions["errors"] = validation.Errors;

        http.Response.StatusCode = status;
        var context = new ProblemDetailsContext { HttpContext = http, ProblemDetails = problem, Exception = ex };
        if (await problemDetails.TryWriteAsync(context)) return true;

        // Accept без JSON (Swagger UI за замовчуванням шле "text/plain") — все одно відповідаємо problem+json,
        // інакше спрацює стандартний обробник і поверне загальну відповідь "status": 500
        problem.Extensions.TryAdd("traceId", System.Diagnostics.Activity.Current?.Id ?? http.TraceIdentifier);
        await http.Response.WriteAsJsonAsync(problem, problem.GetType(), (System.Text.Json.JsonSerializerOptions?)null,
            "application/problem+json", ct);
        return true;
    }
}
