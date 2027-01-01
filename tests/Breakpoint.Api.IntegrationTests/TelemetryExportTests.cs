using System.Diagnostics;
using System.Diagnostics.Metrics;
using Breakpoint.Api.IntegrationTests.Infrastructure;

namespace Breakpoint.Api.IntegrationTests;

/// <summary>What the control plane sends to Application Insights, and what it leaves out.</summary>
public sealed class TelemetryExportTests(SqlServerFixture sql)
{
    /// <summary>
    /// The end of a run is logged once, and alerts and queries depend on that one line. A dropped trace takes its logs
    /// with it, so the control plane keeps every trace (ADR-067).
    /// </summary>
    [Fact]
    public async Task Every_trace_is_kept_however_many_arrive_at_once()
    {
        await using var factory = CreateExportingFactory();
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

    /// <summary>Exported around the clock, they filled almost half of the daily log cap, and nothing reads them (ADR-068).</summary>
    [Fact]
    public async Task Metrics_of_outgoing_http_connections_are_not_exported()
    {
        await using var factory = CreateExportingFactory();
        _ = factory.Services;
        using var outgoing = new Meter("System.Net.Http");
        using var incoming = new Meter("Microsoft.AspNetCore.Hosting");
        using var own = new Meter("Breakpoint");

        // An instrument is enabled when somebody collects it.
        Assert.False(outgoing.CreateUpDownCounter<long>("http.client.open_connections").Enabled);
        Assert.False(outgoing.CreateHistogram<double>("http.client.request.duration").Enabled);
        Assert.True(incoming.CreateHistogram<double>("http.server.request.duration").Enabled);
        Assert.True(own.CreateCounter<long>("runs.started").Enabled);
    }

    private ApiFactory CreateExportingFactory()
    {
        // The exporter's own usage statistics go to Microsoft, and no test may send anything outside localhost (§18).
        Environment.SetEnvironmentVariable("APPLICATIONINSIGHTS_STATSBEAT_DISABLED", "true");
        return new ApiFactory(sql.ConnectionString, new Dictionary<string, string?>
        {
            // Nothing listens there: what counts is what would be sent, not its delivery.
            ["APPLICATIONINSIGHTS_CONNECTION_STRING"] =
                "InstrumentationKey=00000000-0000-0000-0000-000000000001;IngestionEndpoint=http://localhost:1/;LiveEndpoint=http://localhost:1/",
        });
    }
}
