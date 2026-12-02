using System.Diagnostics;
using System.Diagnostics.Metrics;
using Yarp.ReverseProxy.Forwarder;
using Yarp.ReverseProxy.Model;

namespace StayHub.ApiGateway.Infrastructure;

/// <summary>
/// Метрики Gateway (Meter з іменем застосунку підхоплює ServiceDefaults → вкладка Metrics у Dashboard):
/// кількість запитів (→ RPS), тривалість (→ середній час), помилки маршрутизації (→ частка помилок).
/// </summary>
public sealed class GatewayMetrics
{
    public const string MeterName = "StayHub.ApiGateway";

    private readonly Counter<long> _requests;
    private readonly Histogram<double> _duration;
    private readonly Counter<long> _proxyErrors;

    public GatewayMetrics(IMeterFactory meterFactory)
    {
        var meter = meterFactory.Create(MeterName);
        _requests = meter.CreateCounter<long>("stayhub.gateway.requests", "{request}", "Requests handled by the gateway");
        _duration = meter.CreateHistogram<double>("stayhub.gateway.request.duration", "ms", "Gateway request duration");
        _proxyErrors = meter.CreateCounter<long>("stayhub.gateway.proxy.errors", "{error}", "Failed forwards to services");
    }

    public void Record(string route, string cluster, int statusCode, double elapsedMs)
    {
        var tags = new TagList { { "route", route }, { "cluster", cluster }, { "status_code", statusCode } };
        _requests.Add(1, tags);
        _duration.Record(elapsedMs, tags);
    }

    public void ProxyError(string cluster, ForwarderError error)
        => _proxyErrors.Add(1, new TagList { { "cluster", cluster }, { "error", error.ToString() } });
}

/// <summary>
/// Логування трафіку Gateway: вхідний запит (IP клієнта), рішення про маршрутизацію (route → cluster → destination),
/// результат (статус, тривалість, розмір) і помилки недоступних сервісів (timeout, connection refused).
/// Виконується після CorrelationIdMiddleware — тож усі записи містять CorrelationId.
/// </summary>
public sealed class GatewayLoggingMiddleware(RequestDelegate next, ILogger<GatewayLoggingMiddleware> logger, GatewayMetrics metrics)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var started = Stopwatch.GetTimestamp();
        logger.LogInformation("Gateway received {Method} {Path}{Query} from {ClientIp}",
            context.Request.Method, context.Request.Path, context.Request.QueryString, context.Connection.RemoteIpAddress);

        await next(context);

        var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        var proxy = context.Features.Get<IReverseProxyFeature>();
        var route = proxy?.Route.Config.RouteId ?? "(none)";
        var cluster = proxy?.Cluster?.Config.ClusterId ?? "(none)";
        var destination = proxy?.ProxiedDestination?.Model.Config.Address;

        var error = context.Features.Get<IForwarderErrorFeature>();
        if (error is not null)
        {
            metrics.ProxyError(cluster, error.Error);
            logger.LogError(error.Exception,
                "Gateway failed to forward {Method} {Path} via route {Route} to cluster {Cluster} ({Destination}): {ForwarderError}",
                context.Request.Method, context.Request.Path, route, cluster, destination, error.Error);
        }

        metrics.Record(route, cluster, context.Response.StatusCode, elapsed);
        logger.LogInformation(
            "Gateway routed {Method} {Path} -> route {Route}, cluster {Cluster}, destination {Destination}: {StatusCode} in {ElapsedMs:0.0} ms, {ResponseBytes} bytes",
            context.Request.Method, context.Request.Path, route, cluster, destination,
            context.Response.StatusCode, elapsed, context.Response.ContentLength);
    }
}
