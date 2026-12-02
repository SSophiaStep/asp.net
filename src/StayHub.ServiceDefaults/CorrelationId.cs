using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Serilog.Context;

namespace StayHub.ServiceDefaults;

/// <summary>
/// Наскрізний ідентифікатор звернення (бізнес-ідентифікатор, на відміну від технічного TraceId OpenTelemetry).
/// Створюється один раз на вході в систему (зазвичай у Gateway), далі передається заголовком X-Correlation-Id.
/// </summary>
public sealed class CorrelationIdMiddleware(RequestDelegate next, ILogger<CorrelationIdMiddleware> logger)
{
    public const string HeaderName = "X-Correlation-Id";
    public const string LogProperty = "CorrelationId";

    public async Task InvokeAsync(HttpContext context)
    {
        var generated = false;
        if (!context.Request.Headers.TryGetValue(HeaderName, out var value) || string.IsNullOrWhiteSpace(value))
        {
            value = Guid.NewGuid().ToString();
            context.Request.Headers[HeaderName] = value;     // далі його побачать YARP і CorrelationIdHandler
            generated = true;
        }

        var correlationId = value.ToString();
        context.TraceIdentifier = correlationId;              // traceId у ProblemDetails = CorrelationId
        context.Response.OnStarting(() =>
        {
            context.Response.Headers[HeaderName] = correlationId;
            return Task.CompletedTask;
        });

        using (LogContext.PushProperty(LogProperty, correlationId))
        using (logger.BeginScope(new Dictionary<string, object> { [LogProperty] = correlationId }))  // для OTLP-логів
        {
            if (generated)
                logger.LogDebug("Generated new CorrelationId {CorrelationId} for {Method} {Path}",
                    correlationId, context.Request.Method, context.Request.Path);

            logger.LogInformation("Request started {Method} {Path}", context.Request.Method, context.Request.Path);
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                await next(context);
            }
            finally
            {
                logger.LogInformation("Request finished {Method} {Path} with {StatusCode} in {ElapsedMs:0.0} ms",
                    context.Request.Method, context.Request.Path, context.Response.StatusCode,
                    System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            }
        }
    }
}

/// <summary>Додає CorrelationId поточного запиту у вихідні HTTP-виклики до інших сервісів.</summary>
public sealed class CorrelationIdHandler(IHttpContextAccessor accessor) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var id = accessor.HttpContext?.Request.Headers[CorrelationIdMiddleware.HeaderName].ToString();
        if (!string.IsNullOrEmpty(id) && !request.Headers.Contains(CorrelationIdMiddleware.HeaderName))
            request.Headers.TryAddWithoutValidation(CorrelationIdMiddleware.HeaderName, id);
        return base.SendAsync(request, ct);
    }
}
