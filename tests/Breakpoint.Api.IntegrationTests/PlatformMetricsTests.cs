using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using Breakpoint.Api.Infrastructure;
using Breakpoint.Api.IntegrationTests.Infrastructure;
using Breakpoint.Contracts.Agents;
using Microsoft.Extensions.DependencyInjection;

namespace Breakpoint.Api.IntegrationTests;

/// <summary>The platform's custom metrics and spans (§16.1): dashboards depend on the names, tags and counts.</summary>
[Collection(RunHarness.Collection)]
public sealed class PlatformMetricsTests(SqlServerFixture sql)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_run_is_counted_once_when_it_starts_and_once_when_it_ends()
    {
        await using var h = await RunHarness.StartAsync(sql);
        using var metrics = new MetricRecorder(h);
        var agent = await h.RegisterAgentAsync();
        var run = await h.StartRunAsync();
        await agent.NextJobAsync();
        await agent.StartedAsync(run.Id);
        await agent.StartedAsync(run.Id); // a retried acknowledgement
        (await agent.MetricsAsync(run.Id, 0, RunHarness.Second(0))).EnsureSuccessStatusCode();
        (await agent.MetricsAsync(run.Id, 1, RunHarness.Second(1))).EnsureSuccessStatusCode();
        (await agent.FinishedAsync(run.Id, RunEndReason.Completed)).EnsureSuccessStatusCode();
        (await agent.FinishedAsync(run.Id, RunEndReason.Completed)).EnsureSuccessStatusCode();

        Assert.Equal(["1"], metrics.Of("runs.started"));
        Assert.Equal(["1 verdict=Passed"], metrics.Of("runs.completed"));
        Assert.Empty(metrics.Of("runs.failed"));
        Assert.Equal(2, metrics.Of("agent.metrics.ingest_ms").Count);
    }

    [Fact]
    public async Task Lost_and_timed_out_runs_are_failures_and_cancelled_ones_are_not()
    {
        await using var h = await RunHarness.StartAsync(sql);
        using var metrics = new MetricRecorder(h);
        var agent = await h.RegisterAgentAsync();
        var lost = await h.StartRunAsync();
        await agent.NextJobAsync();
        await agent.StartedAsync(lost.Id);
        // The cancel flag alone is not a new status: it must not count the run as started again.
        (await h.User.PostAsync($"/api/runs/{lost.Id}/cancel", null, Ct)).EnsureSuccessStatusCode();
        h.Clock.Advance(TimeSpan.FromSeconds(20));
        await h.SweepAsync();

        await h.StartRunAsync();
        h.Clock.Advance(TimeSpan.FromMinutes(31));
        await h.SweepAsync();

        var cancelled = await h.StartRunAsync();
        (await h.User.PostAsync($"/api/runs/{cancelled.Id}/cancel", null, Ct)).EnsureSuccessStatusCode();

        Assert.Equal(["1"], metrics.Of("runs.started"));
        Assert.Equal(["1 reason=AgentLost", "1 reason=TimedOut"], metrics.Of("runs.failed"));
        Assert.Empty(metrics.Of("runs.completed"));
    }

    [Fact]
    public async Task A_failed_ownership_check_is_counted_by_method()
    {
        await using var h = await RunHarness.StartAsync(sql);
        using var metrics = new MetricRecorder(h);
        h.Site.ServeVerificationFile("something else");

        await h.User.PostAsync($"/api/targets/{h.TargetId}/verify", null, Ct);

        Assert.Equal(["1 method=HttpFile"], metrics.Of("verification.failed"));
    }

    [Fact]
    public async Task The_heartbeat_lag_grows_while_an_agent_is_silent()
    {
        await using var h = await RunHarness.StartAsync(sql);
        using var metrics = new MetricRecorder(h);
        var agent = await h.RegisterAgentAsync();
        metrics.Collect();
        Assert.Empty(metrics.Of("agent.heartbeat.lag_s"));

        (await agent.Http.PostAsync("/api/agent/heartbeat", System.Net.Http.Json.JsonContent.Create(
            new HeartbeatRequest("1.0", 1, 1, 1, null)), Ct)).EnsureSuccessStatusCode();
        h.Clock.Advance(TimeSpan.FromSeconds(42));
        metrics.Collect();

        Assert.Equal([$"42 agent={agent.Id}"], metrics.Of("agent.heartbeat.lag_s"));
    }

    [Fact]
    public async Task Start_checks_ingestion_and_the_summary_are_spans_that_name_the_run()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var spans = new ConcurrentQueue<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == PlatformActivities.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = spans.Enqueue,
        };
        ActivitySource.AddActivityListener(listener);
        var agent = await h.RegisterAgentAsync();
        var run = await h.StartRunAsync();
        await agent.NextJobAsync();
        await agent.StartedAsync(run.Id);
        (await agent.MetricsAsync(run.Id, 0, RunHarness.Second(0))).EnsureSuccessStatusCode();
        (await agent.FinishedAsync(run.Id, RunEndReason.Completed)).EnsureSuccessStatusCode();

        // The source is process-wide and other test classes run at the same time: look at this run only.
        var own = spans.Where(s => Equals(s.GetTagItem("run.id"), run.Id.ToString())).Select(s => s.OperationName);
        Assert.Equal(["run.start", "metrics.ingest", "summary.compute"], own);
    }

    [Fact]
    public async Task With_a_connection_string_the_exporter_listens_to_the_meter_and_the_spans()
    {
        // Every endpoint is a closed port of this machine: tests send nothing outside it.
        Environment.SetEnvironmentVariable("APPLICATIONINSIGHTS_STATSBEAT_DISABLED", "true");
        await using var factory = new ApiFactory(sql.ConnectionString, new Dictionary<string, string?>
        {
            ["APPLICATIONINSIGHTS_CONNECTION_STRING"] =
                $"InstrumentationKey={Guid.NewGuid()};IngestionEndpoint=http://127.0.0.1:9/;LiveEndpoint=http://127.0.0.1:9/",
        });

        var probe = factory.Services.GetRequiredService<IMeterFactory>().Create(PlatformMetrics.MeterName).CreateCounter<int>("probe");

        Assert.True(probe.Enabled);
        Assert.True(PlatformActivities.Source.HasListeners());
    }

    /// <summary>Records what one API instance measures; the scope tells its meter from those of parallel tests.</summary>
    private sealed class MetricRecorder : IDisposable
    {
        private readonly MeterListener _listener = new();
        private readonly ConcurrentQueue<(string Name, string Text)> _values = new();

        public MetricRecorder(RunHarness harness)
        {
            var factory = harness.Factory.Services.GetRequiredService<IMeterFactory>();
            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == PlatformMetrics.MeterName && ReferenceEquals(instrument.Meter.Scope, factory))
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            };
            _listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) => Add(instrument, value, tags));
            _listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) => Add(instrument, value, tags));
            _listener.Start();
        }

        public void Collect() => _listener.RecordObservableInstruments();

        public IReadOnlyList<string> Of(string name) => [.. _values.Where(v => v.Name == name).Select(v => v.Text)];

        private void Add(Instrument instrument, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
        {
            var text = value.ToString("0", System.Globalization.CultureInfo.InvariantCulture);
            foreach (var tag in tags)
            {
                text += $" {tag.Key}={tag.Value}";
            }

            _values.Enqueue((instrument.Name, text));
        }

        public void Dispose() => _listener.Dispose();
    }
}
