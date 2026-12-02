using FluentValidation;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using MongoDB.Driver;
using StayHub.Reviews.Domain.Exceptions;

namespace StayHub.Reviews.WebApi.Infrastructure;

/// <summary>
/// Глобальний обробник (IExceptionHandler + AddProblemDetails): доменні, валідаційні та MongoDB-специфічні винятки →
/// HTTP-статус + ProblemDetails. Валідація — ValidationProblemDetails з переліком помилок по полях.
/// </summary>
public sealed class ApiExceptionHandler(
    IProblemDetailsService problemDetails,
    IHostEnvironment environment,
    ILogger<ApiExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext http, Exception ex, CancellationToken ct)
    {
        var (status, title) = ex switch
        {
            NotFoundException => (StatusCodes.Status404NotFound, "Resource not found"),
            ValidationException => (StatusCodes.Status400BadRequest, "One or more validation errors occurred."),
            DomainException => (StatusCodes.Status400BadRequest, "Business rule violation"),
            ConflictException => (StatusCodes.Status409Conflict, "Conflict"),
            MongoWriteException { WriteError.Category: ServerErrorCategory.DuplicateKey }
                => (StatusCodes.Status409Conflict, "Duplicate key"),
            MongoWriteException => (StatusCodes.Status400BadRequest, "Write rejected by database"),
            MongoConnectionException or TimeoutException
                => (StatusCodes.Status503ServiceUnavailable, "Database unavailable"),
            _ => (StatusCodes.Status500InternalServerError, "Unexpected error")
        };

        if (status >= 500)
            logger.LogError(ex, "Request {Method} {Path} failed with {StatusCode}", http.Request.Method, http.Request.Path, status);
        else
            logger.LogWarning("Request {Method} {Path} rejected with {StatusCode} ({ExceptionType}): {Message}",
                http.Request.Method, http.Request.Path, status, ex.GetType().Name, ex.Message);

        ProblemDetails problem = ex is ValidationException validation
            ? new ValidationProblemDetails(validation.Errors
                .GroupBy(e => e.PropertyName)
                .ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).Distinct().ToArray()))
            : new ProblemDetails
            {
                Detail = ex switch
                {
                    MongoWriteException { WriteError.Category: ServerErrorCategory.DuplicateKey }
                        => "A document with the same unique key already exists",
                    MongoException or TimeoutException when !environment.IsDevelopment()
                        => "Database error. Use traceId to find details in logs.",
                    _ when status >= 500 && !environment.IsDevelopment()
                        => "An unexpected error occurred. Use traceId to find details in logs.",
                    _ => ex.Message
                }
            };

        problem.Status = status;
        problem.Title = title;
        problem.Type = status switch
        {
            400 => "https://tools.ietf.org/html/rfc9110#section-15.5.1",
            404 => "https://tools.ietf.org/html/rfc9110#section-15.5.5",
            409 => "https://tools.ietf.org/html/rfc9110#section-15.5.10",
            503 => "https://tools.ietf.org/html/rfc9110#section-15.6.4",
            _ => "https://tools.ietf.org/html/rfc9110#section-15.6.1"
        };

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
