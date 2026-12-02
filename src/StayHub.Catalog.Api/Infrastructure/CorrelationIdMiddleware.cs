using Serilog.Context;

namespace StayHub.Catalog.Api.Infrastructure;

/// <summary>Додає до кожного запису логу CorrelationId і RequestPath; повертає X-Correlation-ID клієнту.</summary>
public sealed class CorrelationIdMiddleware(RequestDelegate next)
{
    public const string HeaderName = "X-Correlation-ID";

    public async Task InvokeAsync(HttpContext context)
    {
        var correlationId = context.Request.Headers.TryGetValue(HeaderName, out var value)
                            && !string.IsNullOrWhiteSpace(value) && value.ToString().Length <= 64
            ? value.ToString()
            : context.TraceIdentifier;

        context.TraceIdentifier = correlationId;
        context.Response.Headers[HeaderName] = correlationId;

        using (LogContext.PushProperty("CorrelationId", correlationId))
        using (LogContext.PushProperty("RequestPath", context.Request.Path.Value))
        using (LogContext.PushProperty("UserId", context.User.Identity?.IsAuthenticated == true
                   ? context.User.Identity.Name : "anonymous"))
        {
            await next(context);
        }
    }
}
