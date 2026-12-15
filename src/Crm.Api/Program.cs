using System.Diagnostics;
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
    catch (DbUpdateConcurrencyException)
    {
        context.Response.StatusCode = 409;
        await context.Response.WriteAsJsonAsync(new { error = "Someone else decided this proposal at the same time. Refresh and check." });
    }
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
// Visual Studio does not always open the browser, so the app does it once it is really listening.
// Switched on by "OpenBrowser" in launchSettings.json (Development only).
if (app.Environment.IsDevelopment() && config.GetValue<bool>("OpenBrowser"))
    app.Lifetime.ApplicationStarted.Register(() =>
    {
        try { Process.Start(new ProcessStartInfo(app.Urls.First()) { UseShellExecute = true }); }
        catch (Exception ex) { app.Logger.LogWarning(ex, "Could not open the browser; open {Url} yourself", app.Urls.First()); }
    });

app.Run();
