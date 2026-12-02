using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace StayHub.ServiceDefaults;

/// <summary>
/// JSON-відповідь health endpoint з деталями кожної перевірки:
/// { "status": "Degraded", "totalDurationMs": 12.3, "checks": [ { "name": "redis-cache", "status": "Degraded", ... } ] }.
/// Код відповіді: Healthy/Degraded → 200, Unhealthy → 503 (стандартна поведінка ASP.NET Core).
/// </summary>
public static class HealthResponseWriter
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static Task WriteJsonAsync(HttpContext context, HealthReport report)
    {
        context.Response.ContentType = "application/json; charset=utf-8";
        var body = new
        {
            status = report.Status.ToString(),
            totalDurationMs = Math.Round(report.TotalDuration.TotalMilliseconds, 1),
            checks = report.Entries.Select(e => new
            {
                name = e.Key,
                status = e.Value.Status.ToString(),
                durationMs = Math.Round(e.Value.Duration.TotalMilliseconds, 1),
                description = e.Value.Description,
                tags = e.Value.Tags,
                error = e.Value.Exception?.GetType().Name,                 // тип помилки без stack trace і секретів
                data = e.Value.Data.Count == 0 ? null : e.Value.Data
            })
        };
        return context.Response.WriteAsync(JsonSerializer.Serialize(body, Json));
    }
}
