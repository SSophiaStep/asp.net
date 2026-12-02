using System.Reflection;
using Microsoft.OpenApi.Models;
using Serilog;
using Serilog.Events;
using StayHub.Catalog.Api.Infrastructure;
using StayHub.Catalog.Bll;

var builder = WebApplication.CreateBuilder(args);

// ---------- Рядок підключення: appsettings.json → ConnectionStrings:CatalogDb,
// перевизначається змінною ConnectionStrings__CatalogDb (так його передає Aspire)
var connectionString = builder.Configuration.GetConnectionString("CatalogDb")
    ?? throw new InvalidOperationException("Connection string 'CatalogDb' is missing");

// ---------- Serilog: структуровані логи (властивості — ключі), sink: console + file.
// SQL-команди EF Core логуються на рівні Information — видно, що eager = 1 запит, explicit = 2.
builder.Host.UseSerilog((ctx, cfg) => cfg
    .ReadFrom.Configuration(ctx.Configuration)
    .MinimumLevel.Override("Microsoft.EntityFrameworkCore.Database.Command", LogEventLevel.Information)
    .Enrich.FromLogContext()
    .Enrich.WithProperty("Service", "catalog-api")
    .WriteTo.Console(outputTemplate:
        "[{Timestamp:HH:mm:ss} {Level:u3}] {CorrelationId} {RequestPath} {SourceContext}: {Message:lj}{NewLine}{Exception}")
    .WriteTo.File("logs/catalog-.log", rollingInterval: RollingInterval.Day, retainedFileCountLimit: 7,
        outputTemplate: "{Timestamp:O} [{Level:u3}] {CorrelationId} {RequestPath} {SourceContext}: {Message:lj} {Properties:j}{NewLine}{Exception}"));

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

// ---------- Міграції + програмний сідінг (ідемпотентні). Сідінг вимикається в production.
if (app.Configuration.GetValue("Database:MigrateOnStartup", true))
{
    var seed = app.Configuration.GetValue("Database:Seed", true) && !app.Environment.IsProduction();
    await app.Services.MigrateAndSeedCatalogAsync(seed, app.Logger);
}

app.UseMiddleware<CorrelationIdMiddleware>();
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
