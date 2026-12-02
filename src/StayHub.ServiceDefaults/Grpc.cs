using System.Diagnostics;
using Grpc.Core;
using Grpc.Core.Interceptors;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace StayHub.ServiceDefaults;

/// <summary>
/// Лаб. 06: спільні налаштування gRPC-серверів платформи.
/// </summary>
public static class GrpcDefaults
{
    /// <summary>Ім'я endpoint в AppHost і змінна з його портом.</summary>
    public const string EndpointName = "grpc";
    public const string PortVariable = "GRPC_PORT";

    /// <summary>
    /// gRPC працює поверх HTTP/2. Без TLS HTTP/2 не можна узгодити з HTTP/1.1 на тому самому порту (ALPN працює лише з TLS),
    /// тому gRPC отримує окремий endpoint «лише HTTP/2» (h2c), а REST/Swagger лишаються на основному HTTP/1.1-порту.
    /// Порт задає GRPC_PORT (AppHost: WithHttpEndpoint(name: "grpc", env: "GRPC_PORT"); без Aspire — launchSettings).
    /// </summary>
    public static WebApplicationBuilder AddGrpcEndpoint(this WebApplicationBuilder builder)
    {
        if (!int.TryParse(builder.Configuration[PortVariable], out var grpcPort)) return builder;

        var urls = builder.Configuration[WebHostDefaults.ServerUrlsKey];          // ASPNETCORE_URLS
        if (string.IsNullOrWhiteSpace(urls) && builder.Configuration["HTTP_PORTS"] is { Length: > 0 } ports)
            urls = string.Join(';', ports.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(p => $"http://*:{p}"));
        if (string.IsNullOrWhiteSpace(urls)) urls = "http://localhost:5000";

        if (!urls.Split(';').Any(u => u.TrimEnd('/').EndsWith($":{grpcPort}", StringComparison.Ordinal)))
            builder.WebHost.UseUrls($"{urls};http://localhost:{grpcPort}");

        builder.WebHost.ConfigureKestrel(kestrel => kestrel.ConfigureEndpointDefaults(listen =>
        {
            if (listen.IPEndPoint?.Port == grpcPort) listen.Protocols = HttpProtocols.Http2;
        }));
        return builder;
    }
}

/// <summary>
/// Серверний interceptor: кожен вхідний gRPC-виклик логується зі структурованими властивостями —
/// метод, клієнт (peer), статус, тривалість; помилки — з винятком. CorrelationId потрапляє в записи
/// через LogContext (CorrelationIdMiddleware читає його з HTTP/2-заголовків = метаданих gRPC).
/// </summary>
public sealed class GrpcLoggingInterceptor(ILogger<GrpcLoggingInterceptor> logger) : Interceptor
{
    public override async Task<TResponse> UnaryServerHandler<TRequest, TResponse>(
        TRequest request, ServerCallContext context, UnaryServerMethod<TRequest, TResponse> continuation)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            var response = await continuation(request, context);
            logger.LogInformation("gRPC {GrpcMethod} from {Peer}: {GrpcStatus} in {ElapsedMs:0.0} ms",
                context.Method, context.Peer, StatusCode.OK, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            return response;
        }
        catch (RpcException ex)
        {
            var level = ex.StatusCode is StatusCode.Internal or StatusCode.Unknown ? LogLevel.Error : LogLevel.Warning;
            logger.Log(level, ex, "gRPC {GrpcMethod} from {Peer}: {GrpcStatus} in {ElapsedMs:0.0} ms — {Detail}",
                context.Method, context.Peer, ex.StatusCode, Stopwatch.GetElapsedTime(started).TotalMilliseconds, ex.Status.Detail);
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "gRPC {GrpcMethod} from {Peer}: unhandled exception in {ElapsedMs:0.0} ms",
                context.Method, context.Peer, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            throw new RpcException(new Status(StatusCode.Internal, "Internal server error"));
        }
    }
}
