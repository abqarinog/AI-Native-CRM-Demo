using Crm.AI.Gateway;
using Crm.AI.Orchestration;
using Crm.AI.ControlPlane;
using Crm.AI.Observability;
using Crm.Api;
using Crm.Application;
using Crm.Domain;
using Crm.Infrastructure;
using Microsoft.EntityFrameworkCore;
using OpenTelemetry.Trace;
using System.Text.Json.Serialization;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

builder.Services.AddApplication();
builder.Services.AddInfrastructure(config["Database:Provider"]!, config.GetConnectionString("Crm")!);
builder.Services.AddModelGateway(config.GetSection("Ai:Gateway").Get<GatewayOptions>()!);
builder.Services.AddAiRuntime(config.GetSection("Ai:ControlPlane").Get<AiSettings>()!);
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

// Optional export to any OTLP backend (for example the .NET Aspire dashboard).
if (!string.IsNullOrEmpty(config["OTEL_EXPORTER_OTLP_ENDPOINT"]))
    builder.Services.AddOpenTelemetry().WithTracing(t => t.AddSource(AiTelemetry.SourceName).AddOtlpExporter());

var app = builder.Build();
app.Services.GetRequiredService<TraceCollector>();

// First run: create and seed the database.
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<CrmDbContext>();
    await db.Database.EnsureCreatedAsync();
    if (!await db.Users.AnyAsync())
        await Seed.ResetAsync(db, scope.ServiceProvider.GetRequiredService<IClock>().Today);
}

app.Use(async (context, next) =>
{
    try { await next(); }
    catch (Exception ex) when (ex is AccessDeniedException or NotFoundException or ArgumentException or InvalidOperationException or ModelUnavailableException)
    {
        context.Response.StatusCode = ex switch
        {
            AccessDeniedException => 403, NotFoundException => 404, ModelUnavailableException => 503, _ => 400
        };
        await context.Response.WriteAsJsonAsync(new { error = ex.Message });
    }
});
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapCrm();
app.MapAi();
app.Run();
