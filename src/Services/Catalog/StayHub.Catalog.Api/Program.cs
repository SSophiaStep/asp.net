using System.Reflection;
using Microsoft.OpenApi.Models;
using Serilog;
using StayHub.Catalog.Api.Infrastructure;
using StayHub.Catalog.Bll;

var builder = WebApplication.CreateBuilder(args);

// ---------- Лаб. 05: спільні налаштування платформи (Serilog, OpenTelemetry, health checks, service discovery)
builder.AddServiceDefaults();

// ---------- Рядок підключення: appsettings.json → ConnectionStrings:CatalogDb,
// перевизначається змінною ConnectionStrings__CatalogDb (так його передає Aspire)
var connectionString = builder.Configuration.GetConnectionString("CatalogDb")
    ?? throw new InvalidOperationException("Connection string 'CatalogDb' is missing");

// ---------- DI: DbContext + Unit of Work + сервіси (Scoped), AutoMapper, FluentValidation
builder.Services.AddCatalogServices(connectionString, builder.Configuration["AutoMapper:LicenseKey"]);

builder.Services.AddControllers();
builder.Services.AddProblemDetails(o => o.CustomizeProblemDetails = ctx =>
{
    ctx.ProblemDetails.Instance ??= $"{ctx.HttpContext.Request.Method} {ctx.HttpContext.Request.Path}";
    ctx.ProblemDetails.Extensions["traceId"] = ctx.HttpContext.TraceIdentifier;
});
builder.Services.AddExceptionHandler<CatalogExceptionHandler>();

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(o =>
{
    o.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "StayHub Catalog API",
        Version = "v1",
        Description = "Мікросервіс «Каталог готелів» (Лаб. 03): EF Core Code-First, Repository/Unit of Work, " +
                      "Specification, пагінація/фільтрація/сортування, FluentValidation, ProblemDetails"
    });
    var xml = Path.Combine(AppContext.BaseDirectory, $"{Assembly.GetExecutingAssembly().GetName().Name}.xml");
    if (File.Exists(xml)) o.IncludeXmlComments(xml);
});

var app = builder.Build();
app.MapDefaultEndpoints();                          // CorrelationId middleware, /health, /alive

// ---------- Міграції + програмний сідінг (ідемпотентні). Сідінг вимикається в production.
if (app.Configuration.GetValue("Database:MigrateOnStartup", true))
{
    var seed = app.Configuration.GetValue("Database:Seed", true) && !app.Environment.IsProduction();
    await app.Services.MigrateAndSeedCatalogAsync(seed, app.Logger);
}

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseSerilogRequestLogging();

app.UseSwagger();
app.UseSwaggerUI(o => o.DocumentTitle = "StayHub Catalog API");

app.MapGet("/", () => Results.Redirect("/swagger")).ExcludeFromDescription();
app.MapControllers();

app.Run();

/// <summary>Потрібно для WebApplicationFactory у тестах.</summary>
public partial class Program { }
