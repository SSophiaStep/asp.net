using StayHub.Security;
using StayHub.Messaging;
using StayHub.Reviews.WebApi.Grpc;
using StayHub.ServiceDefaults;
using System.Reflection;
using System.Text.Json.Serialization;
using Microsoft.OpenApi.Models;
using Serilog;
using StayHub.Reviews.Application;
using StayHub.Reviews.Infrastructure;
using StayHub.Reviews.WebApi.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

// ---------- Лаб. 05: спільні налаштування платформи (Serilog, OpenTelemetry, health checks, service discovery)
builder.AddServiceDefaults();

// ---------- Лаб. 06: gRPC для внутрішніх викликів (окремий HTTP/2-endpoint) з interceptor логування
builder.AddGrpcEndpoint();
builder.Services.AddGrpc(o => o.Interceptors.Add<GrpcLoggingInterceptor>());

// ---------- Лаб. 08: RabbitMQ + consumer подій Каталогу (черга reviews.catalog-sync, DLQ, повтори)
builder.AddEventBus();
builder.AddEventConsumer(CatalogTopology.ReviewsSync, routes => routes
    .On<HotelRenamedEvent, StayHub.Reviews.Infrastructure.Messaging.HotelRenamedHandler>());
builder.Services.AddGrpcHealthChecks(o => o.Services.Map("", r => r.Tags.Contains(Extensions.ReadyTag)));   // grpc.health.v1: SERVING ⇔ залежності "ready" здорові


// ---------- Лаб. 09: JWT (Auth Service / IdentityServer audience reviews_api / Keycloak) + [RequirePermission]
builder.AddPlatformAuthentication(ResourceServer.Reviews);

// ---------- Кожен шар реєструє власні залежності
builder.Services
    .AddApplication(builder.Configuration)          // MediatR + Pipeline Behaviors, FluentValidation, AutoMapper
    .AddInfrastructure(builder.Configuration);      // MongoDB: мапінг, контекст, репозиторії, індекси, сідінг, health

builder.Services.AddControllers()
    .AddJsonOptions(o => o.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull);
builder.Services.AddProblemDetails(o => o.CustomizeProblemDetails = ctx =>
{
    ctx.ProblemDetails.Instance ??= $"{ctx.HttpContext.Request.Method} {ctx.HttpContext.Request.Path}";
    ctx.ProblemDetails.Extensions["traceId"] = ctx.HttpContext.TraceIdentifier;
});
builder.Services.AddExceptionHandler<ApiExceptionHandler>();

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(o =>
{
    o.OperationFilter<StayHub.Reviews.WebApi.Infrastructure.IfMatchHeaderFilter>();
    o.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "StayHub Reviews API",
        Version = "v1",
        Description = "Мікросервіс «Відгуки та обговорення» (Лаб. 04): Clean Architecture, CQRS + MediatR, " +
                      "Pipeline Behaviors, Value Objects, MongoDB"
    });
    var xml = Path.Combine(AppContext.BaseDirectory, $"{Assembly.GetExecutingAssembly().GetName().Name}.xml");
    if (File.Exists(xml)) o.IncludeXmlComments(xml);
    o.AddPlatformSecurity(builder.Configuration);                // Лаб. 09: Authorize — Bearer / OAuth2 PKCE
});

var app = builder.Build();
app.MapDefaultEndpoints();                          // CorrelationId middleware, /health, /alive

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseSerilogRequestLogging();

app.UseSwagger();
app.UseSwaggerUI(o => o.UsePlatformOAuth(builder.Configuration, "StayHub Reviews API"));

app.UseAuthentication();                                          // Лаб. 09
app.UseAuthorization();

app.MapGet("/", () => Results.Redirect("/swagger")).ExcludeFromDescription();
app.MapControllers();
app.MapGrpcService<ReviewsGrpcService>();
app.MapGrpcHealthChecksService();                                          // Лаб. 07                                  // Лаб. 06

app.Run();

/// <summary>Потрібно для WebApplicationFactory у тестах.</summary>
public partial class Program { }
