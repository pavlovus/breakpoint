using Azure.Monitor.OpenTelemetry.AspNetCore;
using OpenTelemetry.Instrumentation.AspNetCore;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;

namespace Breakpoint.Api.Infrastructure;

internal static class TelemetryExtensions
{
    /// <summary>
    /// Requests, dependencies (SQL, HTTP), exceptions and logs → Application Insights.
    /// Skipped when no connection string is configured (local runs, tests), because the exporter
    /// refuses to start without one.
    /// </summary>
    public static IServiceCollection AddPlatformTelemetry(this IServiceCollection services, IConfiguration configuration)
    {
        // A share token in a URL is a working credential: request telemetry must not keep it (§0.2, ADR-041).
        // Configured even without an exporter, so tests can check the hook is in place.
        services.Configure<AspNetCoreTraceInstrumentationOptions>(options => options.EnrichWithHttpRequest = (activity, request) =>
        {
            if (RedactPath(request.Path.Value) is { } redacted)
            {
                activity.SetTag("url.path", redacted);
            }
        });

        if (string.IsNullOrWhiteSpace(configuration["APPLICATIONINSIGHTS_CONNECTION_STRING"]))
        {
            return services;
        }

        services.AddOpenTelemetry()
            // service.name becomes the App Insights "cloud role name" (§16.1).
            .ConfigureResource(resource => resource.AddService("breakpoint-api"))
            // Everything is kept. The default keeps 5 traces per second and drops the logs of the others, among them the
            // one line that says how a run ended (ADR-067). One agent and a few people can't fill the daily cap.
            .UseAzureMonitor(options =>
            {
                options.SamplingRatio = 1.0f;
                options.TracesPerSecond = null;
            })
            .WithMetrics(metrics => metrics
                .AddMeter(PlatformMetrics.MeterName)
                // Connection pool details, mostly of the exporter itself: a large part of the daily cap, read by nobody (ADR-068).
                .AddView("http.client.*", MetricStreamConfiguration.Drop))
            .WithTracing(tracing => tracing.AddSource(PlatformActivities.SourceName));
        return services;
    }

    private static readonly string[] SecretPathPrefixes = ["/api/shared/", "/r/"];

    /// <summary>The path with the share token replaced, or null when the path carries no secret.</summary>
    internal static string? RedactPath(string? path)
    {
        foreach (var prefix in SecretPathPrefixes)
        {
            if (path is not null && path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && path.Length > prefix.Length)
            {
                return path[..prefix.Length] + "[redacted]";
            }
        }

        return null;
    }
}
