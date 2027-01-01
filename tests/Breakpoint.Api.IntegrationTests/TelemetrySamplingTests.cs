using System.Diagnostics;
using Breakpoint.Api.IntegrationTests.Infrastructure;

namespace Breakpoint.Api.IntegrationTests;

/// <summary>
/// The end of a run is logged once, and alerts and queries depend on that one line. A dropped trace takes its logs with
/// it, so the control plane keeps every trace (ADR-067).
/// </summary>
public sealed class TelemetrySamplingTests(SqlServerFixture sql)
{
    [Fact]
    public async Task Every_trace_is_kept_however_many_arrive_at_once()
    {
        // The exporter's own usage statistics go to Microsoft, and no test may send anything outside localhost (§18).
        Environment.SetEnvironmentVariable("APPLICATIONINSIGHTS_STATSBEAT_DISABLED", "true");
        await using var factory = new ApiFactory(sql.ConnectionString, new Dictionary<string, string?>
        {
            // Nothing listens there: what counts is the decision to keep a trace, not its delivery.
            ["APPLICATIONINSIGHTS_CONNECTION_STRING"] =
                "InstrumentationKey=00000000-0000-0000-0000-000000000001;IngestionEndpoint=http://localhost:1/;LiveEndpoint=http://localhost:1/",
        });
        _ = factory.Services; // starts the host and with it the tracing
        using var source = new ActivitySource("Breakpoint");

        var kept = 0;
        for (var i = 0; i < 200; i++)
        {
            Activity.Current = null; // each one a trace of its own
            using var activity = source.StartActivity("run.start");
            kept += activity is { Recorded: true } ? 1 : 0;
        }

        Assert.Equal(200, kept);
    }
}
