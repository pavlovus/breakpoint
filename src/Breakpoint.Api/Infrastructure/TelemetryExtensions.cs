using Azure.Monitor.OpenTelemetry.AspNetCore;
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
        if (string.IsNullOrWhiteSpace(configuration["APPLICATIONINSIGHTS_CONNECTION_STRING"]))
        {
            return services;
        }

        services.AddOpenTelemetry()
            // service.name becomes the App Insights "cloud role name" (§16.1).
            .ConfigureResource(resource => resource.AddService("breakpoint-api"))
            .UseAzureMonitor();
        return services;
    }
}
