using System.Text.Json.Serialization;
using Breakpoint.Api.Data;
using Breakpoint.Api.Features.Agents;
using Breakpoint.Api.Features.Ci;
using Breakpoint.Api.Features.Email;
using Breakpoint.Api.Features.PasswordReset;
using Breakpoint.Api.Features.Registration;
using Breakpoint.Api.Features.Runs;
using Breakpoint.Api.Features.Scenarios;
using Breakpoint.Api.Features.Sharing;
using Breakpoint.Api.Features.Targets;
using Breakpoint.Api.Infrastructure;
using Breakpoint.Contracts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Scalar.AspNetCore;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("Default")
    ?? throw new InvalidOperationException("ConnectionStrings:Default is not configured.");

builder.Services.AddDbContext<AppDbContext>((services, options) => options
    // Retries cover transient Azure SQL errors, including "database is resuming" on the free serverless tier.
    .UseSqlServer(connectionString, sql => sql.EnableRetryOnFailure())
    // One singleton for every context: announces run status changes to live viewers (ADR-036).
    .AddInterceptors(services.GetRequiredService<RunStatusBroadcaster>()));

builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUser, HttpCurrentUser>();
builder.Services.AddSingleton(TimeProvider.System);

builder.Services.AddControllers(options =>
    // Every unsafe (POST/PUT/PATCH/DELETE) action validates the antiforgery header (FR-01 AC3).
    // Agent and CI controllers opt out with [IgnoreAntiforgeryToken]: they use bearer schemes, not cookies.
    options.Filters.Add<ValidateAntiforgeryFilter>())
    // Enums travel as names ("Verified"), which the SPA and CI scripts can read without a lookup table.
    .AddJsonOptions(options => options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddProblemDetails();
// Live run view (FR-07). Enums as names, like the REST API; single instance, so no backplane (ADR-036).
builder.Services.AddSignalR()
    .AddJsonProtocol(options => options.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddOpenApi();
// The OpenAPI document is built from these options, not from those of the controllers above. Without them it would describe
// enums as integers and numbers as "number or string", and the SPA types generated from it would be wrong (ADR-060).
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
    options.SerializerOptions.NumberHandling = JsonNumberHandling.Strict;
});
builder.Services.AddPlatformTelemetry(builder.Configuration);

builder.Services.AddHealthChecks()
    .AddCheck<DatabaseHealthCheck>("sql", tags: ["ready"]);

builder.Services.AddPlatformAuth(builder.Configuration, builder.Environment);
// Encrypts auth cookies and secret scenario headers. The name is pinned: by default it is the app's folder, and the
// stored secrets would become unreadable if that ever changed (ADR-046).
builder.Services.AddDataProtection().SetApplicationName("breakpoint");
builder.Services.AddSingleton<ScenarioSecrets>();
builder.Services.AddEmail(builder.Configuration, builder.Environment);
builder.Services.AddRegistration(builder.Configuration);
builder.Services.AddSingleton<PasswordResetLinks>();
builder.Services.Configure<Quotas>(builder.Configuration.GetSection(Quotas.Section));
builder.Services.AddTargets(builder.Configuration, builder.Environment);
builder.Services.AddRunsAndAgents(builder.Configuration);
builder.Services.AddCi();
builder.Services.AddSharing();
builder.Services.Configure<SafetyLimits>(builder.Configuration.GetSection(SafetyLimits.Section));
// This host only: subdomains of a shared domain (azurewebsites.net) are not ours to decide for.
builder.Services.AddHsts(options => options.MaxAge = TimeSpan.FromDays(365));

var app = builder.Build();

app.UseForwardedHeaders();
app.UseSecurityHeaders();
if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
}

app.UseRequestDecompression();

// A malformed or oversized request (e.g. a gzip body that inflates past the size limit) is the client's
// fault: answer with the status Kestrel chose (400/413), not 500.
app.UseExceptionHandler(new ExceptionHandlerOptions
{
    StatusCodeSelector = exception => exception is BadHttpRequestException bad ? bad.StatusCode : StatusCodes.Status500InternalServerError,
});
app.UseStatusCodePages();

// The SPA bundle (built into wwwroot by the pipeline) is public; data comes from authorized /api calls.
app.UseDefaultFiles();
app.UseStaticFiles();

app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().AllowAnonymous();
    app.MapScalarApiReference().AllowAnonymous();
}

// live = the process answers (App Service health probe; no SQL, ADR-031).
// ready = dependencies reachable (pipeline smoke test after deploy).
app.MapHealthChecks("/health/live", new() { Predicate = _ => false }).AllowAnonymous();
app.MapHealthChecks("/health/ready", new() { Predicate = check => check.Tags.Contains("ready") }).AllowAnonymous();

app.MapControllers();
app.MapHub<RunsHub>(RunsHub.Path);

// Unknown /api routes must be a 404, never the SPA's index.html.
app.MapFallback("/api/{**path}", () => Results.Problem(statusCode: StatusCodes.Status404NotFound));
// Client-side routes (/projects/..., /runs/...) are served the SPA shell.
app.MapFallbackToFile("index.html").AllowAnonymous();

await app.SeedAsync();

await app.RunAsync();
