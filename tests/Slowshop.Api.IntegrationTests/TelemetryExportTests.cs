using System.Diagnostics.Metrics;
using Slowshop.Api.IntegrationTests.Infrastructure;

namespace Slowshop.Api.IntegrationTests;

public sealed class TelemetryExportTests(SqlServerFixture sql)
{
    /// <summary>Exported around the clock, they filled almost half of the daily log cap, and nothing reads them (ADR-068).</summary>
    [Fact]
    public async Task Metrics_of_outgoing_http_connections_are_not_exported()
    {
        // The exporter's own usage statistics go to Microsoft, and no test may send anything outside localhost (§18).
        Environment.SetEnvironmentVariable("APPLICATIONINSIGHTS_STATSBEAT_DISABLED", "true");
        await using var factory = new SlowshopFactory(
            sql.ConnectionString,
            appInsights: "InstrumentationKey=00000000-0000-0000-0000-000000000001;IngestionEndpoint=http://localhost:1/;LiveEndpoint=http://localhost:1/");
        _ = factory.Services; // starts the host and with it the metrics
        using var outgoing = new Meter("System.Net.Http");
        using var incoming = new Meter("Microsoft.AspNetCore.Hosting");

        // An instrument is enabled when somebody collects it.
        Assert.False(outgoing.CreateUpDownCounter<long>("http.client.open_connections").Enabled);
        Assert.True(incoming.CreateHistogram<double>("http.server.request.duration").Enabled);
    }
}
