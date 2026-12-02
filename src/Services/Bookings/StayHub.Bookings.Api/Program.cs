using StayHub.Security;
using StayHub.Bookings.Bll.Abstractions;
using StayHub.Bookings.Bll.Events;
using StayHub.Messaging;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using StayHub.Bookings.Api.Grpc;
using StayHub.ServiceDefaults;
using System.Reflection;
using Microsoft.OpenApi.Models;
using Serilog;
using StayHub.Bookings.Api.Infrastructure;
using StayHub.Bookings.Bll;

var builder = WebApplication.CreateBuilder(args);

// ---------- Лаб. 05: спільні налаштування платформи (Serilog, OpenTelemetry, health checks, service discovery)
builder.AddServiceDefaults();

// ---------- Лаб. 06: gRPC для внутрішніх викликів (окремий HTTP/2-endpoint) з interceptor логування
builder.AddGrpcEndpoint();
builder.Services.AddGrpc(o => o.Interceptors.Add<GrpcLoggingInterceptor>());

// ---------- Конфігурація: рядок підключення з appsettings.json,
// перевизначається змінною оточення ConnectionStrings__BookingDb (так його передає й Aspire)
var connectionString = builder.Configuration.GetConnectionString("BookingDb")
    ?? throw new InvalidOperationException("Connection string 'BookingDb' is missing");

// ---------- Лаб. 09: JWT (Auth Service / IdentityServer audience orders_api / Keycloak client orders-api) + [RequirePermission];
// поточний користувач із claims — у бізнес-логіку BLL (власні бронювання, аудит ChangedBy / UpdatedBy)
builder.AddPlatformAuthentication(ResourceServer.Orders);
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUser, HttpCurrentUser>();

// ---------- DI: Unit of Work (Scoped) + сервіси BLL + AutoMapper
builder.Services.AddBookingServices(connectionString, builder.Configuration["AutoMapper:LicenseKey"]);

// ---------- Лаб. 08: RabbitMQ + consumer подій Каталогу (черга bookings.catalog-sync, DLQ, повтори)
builder.AddEventBus();
builder.AddEventConsumer(CatalogTopology.BookingsSync, routes => routes
    .On<RoomTypePriceChangedEvent, RoomTypePriceChangedHandler>()
    .On<HotelRenamedEvent, HotelRenamedHandler>());

// ---------- Лаб. 07: health checks. Легкий запит SELECT 1, таймаут 5 с, тег "ready" → /health/ready
builder.Services.AddHealthChecks()
    .AddSqlServer(new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(connectionString) { ConnectTimeout = 3 }.ConnectionString,
        healthQuery: "SELECT 1;", name: "bookings-db",
        failureStatus: HealthStatus.Unhealthy, tags: ["database", "sql", Extensions.ReadyTag], timeout: TimeSpan.FromSeconds(5));
builder.Services.AddGrpcHealthChecks(o => o.Services.Map("", r => r.Tags.Contains(Extensions.ReadyTag)));   // grpc.health.v1: SERVING ⇔ залежності "ready" здорові


// ---------- Web/API
builder.Services.AddControllers();
builder.Services.AddProblemDetails(o => o.CustomizeProblemDetails = ctx =>
{
    ctx.ProblemDetails.Instance ??= $"{ctx.HttpContext.Request.Method} {ctx.HttpContext.Request.Path}";
    ctx.ProblemDetails.Extensions["traceId"] = ctx.HttpContext.TraceIdentifier;
});
builder.Services.AddExceptionHandler<DomainExceptionHandler>();

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(o =>
{
    o.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "StayHub Booking API",
        Version = "v1",
        Description = "Мікросервіс «Бронювання» (Лаб. 02): DAL (ADO.NET + Dapper, Unit of Work) → BLL → Web/API"
    });
    var xml = Path.Combine(AppContext.BaseDirectory, $"{Assembly.GetExecutingAssembly().GetName().Name}.xml");
    if (File.Exists(xml)) o.IncludeXmlComments(xml);
    o.AddPlatformSecurity(builder.Configuration);                // Лаб. 09: Authorize — Bearer / OAuth2 PKCE
});

var app = builder.Build();
app.MapDefaultEndpoints();                          // CorrelationId middleware, /health, /alive

// ---------- Розгортання БД зі скриптів Лаб. 01 (для порожнього SQL Server у контейнері Aspire)
if (app.Configuration.GetValue<bool>("Database:InitializeOnStartup"))
    await BookingServicesRegistration.InitializeBookingDatabaseAsync(connectionString, app.Logger);

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseSerilogRequestLogging();

// Swagger увімкнено завжди: він потрібен для перевірки лабораторної через адресу з Aspire Dashboard
app.UseSwagger();
app.UseSwaggerUI(o => o.UsePlatformOAuth(builder.Configuration, "StayHub Booking API"));

app.UseAuthentication();                                          // Лаб. 09
app.UseAuthorization();

app.MapGet("/", () => Results.Redirect("/swagger")).ExcludeFromDescription();
app.MapControllers();
app.MapGrpcService<BookingsGrpcService>();
app.MapGrpcHealthChecksService();                                          // Лаб. 07                                  // Лаб. 06

app.Run();

/// <summary>Потрібно для WebApplicationFactory у тестах.</summary>
public partial class Program { }
