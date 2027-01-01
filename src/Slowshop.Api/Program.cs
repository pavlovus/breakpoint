using Azure.Monitor.OpenTelemetry.AspNetCore;
using Microsoft.EntityFrameworkCore;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using Slowshop.Api.Data;
using Slowshop.Api.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("Default")
    ?? throw new InvalidOperationException("ConnectionStrings:Default is not configured.");

builder.Services.AddDbContext<ShopDbContext>(options =>
    options.UseSqlServer(connectionString, sql => sql.EnableRetryOnFailure()));

builder.Services.Configure<DemoOptions>(builder.Configuration.GetSection(DemoOptions.Section));
builder.Services.Configure<VerificationOptions>(builder.Configuration.GetSection(VerificationOptions.Section));
builder.Services.AddSingleton(TimeProvider.System);

builder.Services.AddControllers();
builder.Services.AddProblemDetails();
builder.Services.AddHealthChecks()
    .AddCheck<DatabaseHealthCheck>("sql", tags: ["ready"]);

if (!string.IsNullOrWhiteSpace(builder.Configuration["APPLICATIONINSIGHTS_CONNECTION_STRING"]))
{
    builder.Services.AddOpenTelemetry()
        .ConfigureResource(resource => resource.AddService("slowshop-api"))
        .UseAzureMonitor(options =>
            // A load test produces hundreds of requests per second. Rate-limited sampling keeps
            // ingestion bounded no matter the load, so a test can't blow the 0.1 GB/day cap (§16.1).
            options.TracesPerSecond = builder.Configuration.GetValue("Telemetry:TracesPerSecond", 5.0))
        // Connection pool details, mostly of the exporter itself: a large part of the daily cap, read by nobody (ADR-068).
        .WithMetrics(metrics => metrics.AddView("http.client.*", MetricStreamConfiguration.Drop));
}

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();

app.MapHealthChecks("/health/live", new() { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new() { Predicate = check => check.Tags.Contains("ready") });
app.MapControllers();

app.Run();
