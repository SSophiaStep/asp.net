using System.Reflection;
using Microsoft.OpenApi.Models;
using Serilog;
using StayHub.Bookings.Api.Infrastructure;
using StayHub.Bookings.Bll;

var builder = WebApplication.CreateBuilder(args);

// ---------- Конфігурація: рядок підключення з appsettings.json,
// перевизначається змінною оточення ConnectionStrings__BookingDb (так його передає й Aspire)
var connectionString = builder.Configuration.GetConnectionString("BookingDb")
    ?? throw new InvalidOperationException("Connection string 'BookingDb' is missing");

// ---------- Логування: Serilog (налаштування в секції "Serilog" appsettings.json)
builder.Host.UseSerilog((ctx, cfg) => cfg
    .ReadFrom.Configuration(ctx.Configuration)
    .Enrich.FromLogContext()
    .WriteTo.Console(outputTemplate:
        "[{Timestamp:HH:mm:ss} {Level:u3}] {CorrelationId} {SourceContext}: {Message:lj}{NewLine}{Exception}"));

// ---------- DI: Unit of Work (Scoped) + сервіси BLL + AutoMapper
builder.Services.AddBookingServices(connectionString, builder.Configuration["AutoMapper:LicenseKey"]);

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
});

var app = builder.Build();

// ---------- Розгортання БД зі скриптів Лаб. 01 (для порожнього SQL Server у контейнері Aspire)
if (app.Configuration.GetValue<bool>("Database:InitializeOnStartup"))
    await BookingServicesRegistration.InitializeBookingDatabaseAsync(connectionString, app.Logger);

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseSerilogRequestLogging();

// Swagger увімкнено завжди: він потрібен для перевірки лабораторної через адресу з Aspire Dashboard
app.UseSwagger();
app.UseSwaggerUI(o => o.DocumentTitle = "StayHub Booking API");

app.MapGet("/", () => Results.Redirect("/swagger")).ExcludeFromDescription();
app.MapControllers();

app.Run();

/// <summary>Потрібно для WebApplicationFactory у тестах.</summary>
public partial class Program { }
