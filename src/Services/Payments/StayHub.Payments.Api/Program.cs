using System.Reflection;
using Microsoft.OpenApi.Models;
using Serilog;
using StayHub.Payments.Api.Controllers;
using StayHub.Security;
using StayHub.ServiceDefaults;

// Лаб. 09, Ч. 3 — payments-api (заглушка): JWT трьох видавців + [RequirePermission] на кожному endpoint.
var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
builder.AddPlatformAuthentication(ResourceServer.Payments);

builder.Services.AddSingleton<PaymentStore>();
builder.Services.AddControllers();
builder.Services.AddProblemDetails(o => o.CustomizeProblemDetails = ctx =>
    ctx.ProblemDetails.Extensions["traceId"] = ctx.HttpContext.TraceIdentifier);
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(o =>
{
    o.SwaggerDoc("v1", new OpenApiInfo { Title = "StayHub Payments API (stub)", Version = "v1", Description = "Лаб. 09: payments:read / process / refund — лише admin" });
    o.AddPlatformSecurity(builder.Configuration);
    var xml = Path.Combine(AppContext.BaseDirectory, $"{Assembly.GetExecutingAssembly().GetName().Name}.xml");
    if (File.Exists(xml)) o.IncludeXmlComments(xml);
});

var app = builder.Build();
app.MapDefaultEndpoints();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseSerilogRequestLogging();
app.UseSwagger();
app.UseSwaggerUI(o => o.UsePlatformOAuth(builder.Configuration, "StayHub Payments API"));
app.UseAuthentication();
app.UseAuthorization();
app.MapGet("/", () => Results.Redirect("/swagger")).ExcludeFromDescription();
app.MapControllers();
app.Run();

/// <summary>Точка входу для WebApplicationFactory у тестах.</summary>
public partial class Program { }
