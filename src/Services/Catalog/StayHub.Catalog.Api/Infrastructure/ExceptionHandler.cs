using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using StayHub.Catalog.Domain.Exceptions;

namespace StayHub.Catalog.Api.Infrastructure;

/// <summary>
/// Глобальний обробник: виняток → HTTP-статус + ProblemDetails (RFC 9457).
/// EntityNotFoundException → 404, ValidationException → 400, ConflictException/DomainException → 409, інше → 500.
/// Кожен виняток логується ОДИН раз — тут. Технічні деталі (тип, стек) — лише в Development.
/// </summary>
public sealed class CatalogExceptionHandler(
    IProblemDetailsService problemDetails,
    IHostEnvironment environment,
    ILogger<CatalogExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext http, Exception ex, CancellationToken ct)
    {
        var (status, title) = ex switch
        {
            EntityNotFoundException => (StatusCodes.Status404NotFound, "Resource not found"),
            ValidationException => (StatusCodes.Status400BadRequest, "Validation failed"),
            ConflictException => (StatusCodes.Status409Conflict, "Conflict"),
            DomainException => (StatusCodes.Status409Conflict, "Business rule violation"),
            _ => (StatusCodes.Status500InternalServerError, "Unexpected error")
        };

        if (status >= 500)
            logger.LogError(ex, "Request {Method} {Path} failed", http.Request.Method, http.Request.Path);
        else
            logger.LogWarning("Request {Method} {Path} rejected with {StatusCode}: {Message}",
                http.Request.Method, http.Request.Path, status, ex.Message);

        var expose = status < 500 || environment.IsDevelopment();
        var problem = new ProblemDetails
        {
            Status = status,
            Title = title,
            Detail = expose ? ex.Message : "An unexpected error occurred. Use traceId to find details in logs.",
            Type = status switch
            {
                400 => "https://tools.ietf.org/html/rfc9110#section-15.5.1",
                404 => "https://tools.ietf.org/html/rfc9110#section-15.5.5",
                409 => "https://tools.ietf.org/html/rfc9110#section-15.5.10",
                _ => "https://tools.ietf.org/html/rfc9110#section-15.6.1"
            }
        };
        if (ex is ValidationException validation)
            problem.Extensions["errors"] = validation.Errors;
        if (status >= 500 && environment.IsDevelopment())
            problem.Extensions["exception"] = ex.GetType().FullName;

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
