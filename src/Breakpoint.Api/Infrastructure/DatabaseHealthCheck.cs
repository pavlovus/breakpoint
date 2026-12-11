using Breakpoint.Api.Data;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Breakpoint.Api.Infrastructure;

/// <summary>
/// Readiness = "can open a connection to SQL". Only used by /health/ready, which is called by the
/// pipeline smoke test, NOT by the App Service health probe: probing SQL every minute would keep
/// the free serverless database from ever auto-pausing (ADR-031).
/// </summary>
internal sealed class DatabaseHealthCheck(AppDbContext db) : IHealthCheck
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(Timeout);
        try
        {
            return await db.Database.CanConnectAsync(cts.Token)
                ? HealthCheckResult.Healthy()
                : HealthCheckResult.Unhealthy("Cannot connect to the database.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Typical while a paused serverless database is resuming.
            return HealthCheckResult.Unhealthy($"Database did not answer within {Timeout.TotalSeconds:0} s.");
        }
    }
}
