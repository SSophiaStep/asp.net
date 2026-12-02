using StayHub.Security;
using StayHub.ApiGateway.Infrastructure;
using Yarp.ReverseProxy.Configuration;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();                                 // Serilog, OpenTelemetry, health checks, CorrelationId

// ---------- YARP: маршрути та кластери з appsettings.json (секція ReverseProxy).
// Адреси кластерів — логічні імена (http://bookings-api); реальні адреси підставляє service discovery Aspire.
builder.Services.AddReverseProxy()
    .LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"))
    .AddServiceDiscoveryDestinationResolver()
    .AddTransforms<UserContextTransformProvider>();           // Лаб. 09: X-User-Id / X-User-Name з claims

// ---------- Лаб. 09: валідація JWT у Gateway ПЕРЕД проксіюванням (будь-який із трьох видавців, будь-яка audience).
// Маршрут з AuthorizationPolicy "default" без валідного токена → 401; /auth/** — "anonymous" (login, register ...).
builder.AddPlatformAuthentication(resource: null);

builder.Services.AddSingleton<GatewayMetrics>();

var app = builder.Build();
app.MapDefaultEndpoints();                                    // CorrelationId (генерується тут, на вході), /health, /alive
app.UseMiddleware<GatewayLoggingMiddleware>();                // маршрут, статус, тривалість, помилки — ДО MapReverseProxy
app.UseAuthentication();                                      // Лаб. 09
app.UseAuthorization();

// Довідка про маршрути шлюзу (зручно перевірити, куди піде запит)
app.MapGet("/", (IProxyConfigProvider config) => Results.Ok(new
{
    service = "StayHub API Gateway",
    routes = config.GetConfig().Routes
        .OrderBy(r => r.Order ?? 0).ThenBy(r => r.RouteId)
        .Select(r => new { r.RouteId, path = r.Match.Path, r.ClusterId, r.Order, authorization = r.AuthorizationPolicy })
}));

app.MapReverseProxy();

app.Run();

/// <summary>Точка входу для WebApplicationFactory у тестах.</summary>
public partial class Program { }
