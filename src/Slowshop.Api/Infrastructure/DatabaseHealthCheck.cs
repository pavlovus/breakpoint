using Microsoft.Extensions.Diagnostics.HealthChecks;
using Slowshop.Api.Data;

namespace Slowshop.Api.Infrastructure;

/// <summary>Readiness probe for the pipeline smoke test only; App Service probes /health/live (ADR-031).</summary>
internal sealed class DatabaseHealthCheck(ShopDbContext db) : IHealthCheck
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
            return HealthCheckResult.Unhealthy($"Database did not answer within {Timeout.TotalSeconds:0} s.");
        }
    }
}
