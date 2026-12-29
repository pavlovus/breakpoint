using Breakpoint.Contracts.Scenarios;
using Breakpoint.Engine.Analysis;
using Breakpoint.Engine.Metrics;

namespace Breakpoint.Engine.Tests.Analysis;

/// <summary>Report numbers on known input (§0.2 rule 11): merged percentiles, totals, errors, thresholds, windows.</summary>
public sealed class RunAnalyzerTests
{
    private static ScenarioDefinition Scenario(ScenarioThresholds? thresholds = null, int? expectedStatusOfSecondStep = null) => new()
    {
        Steps =
        [
            new ScenarioStep { Name = "List", Path = "/api/products" },
            new ScenarioStep { Name = "Order", Method = "POST", Path = "/api/orders", ExpectedStatus = expectedStatusOfSecondStep },
        ],
        Stages = [new LoadStage(60, 10)],
        Thresholds = thresholds,
    };

    /// <summary>
    /// <paramref name="ok"/> answers with status 200 taking <paramref name="latencyMs"/> each, plus the given
    /// failures (timeouts take 10 s; connection errors are not in the histogram, like the agent records them).
    /// </summary>
    private static SecondSample Row(
        int second, int step, int ok, long latencyMs = 100, int vus = 10, int http500 = 0, int timeouts = 0, int connectionErrors = 0, int? okStatus = null)
    {
        var histogram = new LatencyHistogram();
        for (var i = 0; i < ok + http500; i++)
        {
            histogram.Record(latencyMs * 1000);
        }

        for (var i = 0; i < timeouts; i++)
        {
            histogram.Record(10_000_000);
        }

        var codes = new Dictionary<int, int>();
        if (ok > 0)
        {
            codes[okStatus ?? 200] = ok;
        }

        if (http500 > 0)
        {
            codes[500] = http500;
        }

        var wrongStatus = okStatus is not null ? ok : 0;
        return new SecondSample
        {
            Second = second,
            StepIndex = step,
            ActiveVirtualUsers = vus,
            Requests = ok + http500 + timeouts + connectionErrors,
            Successes = ok - wrongStatus,
            HttpErrors = http500 + wrongStatus,
            Timeouts = timeouts,
            ConnectionErrors = connectionErrors,
            StatusCodes = codes,
            Histogram = histogram.Encode(),
        };
    }

    [Fact]
    public void Whole_run_percentiles_come_from_merged_histograms_not_from_averaged_seconds()
    {
        // Second 0: 100 requests of 10 ms; second 1: 100 requests of 1 s. Averaging the two per-second p95s
        // would claim 505 ms; the true p95 of the 200 requests is 1 s and the p50 is 10 ms.
        var samples = new[] { Row(0, 0, 100, latencyMs: 10), Row(0, 1, 0), Row(1, 0, 100, latencyMs: 1000), Row(1, 1, 0) };

        var overall = RunAnalyzer.Analyze(Scenario(), samples, 300).Overall;

        Assert.Equal(10_000, overall.P50Us, tolerance: 10);
        Assert.Equal(1_000_000, overall.P95Us, tolerance: 1_000);
        Assert.Equal(1_000_000, overall.MaxUs);
    }

    [Fact]
    public void Totals_rates_and_status_codes_add_up_over_steps_and_seconds()
    {
        var samples = new[]
        {
            Row(0, 0, 90, latencyMs: 100, vus: 5), Row(0, 1, 10, latencyMs: 900, vus: 5),
            Row(1, 0, 80, latencyMs: 100, vus: 8, http500: 10), Row(1, 1, 8, latencyMs: 900, vus: 8, connectionErrors: 2),
        };

        var analysis = RunAnalyzer.Analyze(Scenario(), samples, 300);

        var overall = analysis.Overall;
        Assert.Equal((200, 188, 10, 0, 2), (overall.Requests, overall.Successes, overall.HttpErrors, overall.Timeouts, overall.ConnectionErrors));
        Assert.Equal(6.0, overall.ErrorRatePercent, precision: 10);
        Assert.Equal((2, 100.0, 100, 8), (overall.Seconds, overall.AverageRequestsPerSecond, overall.MaxRequestsPerSecond, overall.PeakVirtualUsers));
        Assert.Equal(new Dictionary<int, long> { [200] = 188, [500] = 10 }, overall.StatusCodes);
        Assert.True(analysis.HasData);

        // Per step, slowest first (FR-08 AC4).
        Assert.Equal(["Order", "List"], analysis.Steps.Select(s => s.Name));
        var order = analysis.Steps[0].Stats;
        Assert.Equal((20, 2, 10), (order.Requests, order.ConnectionErrors, order.MaxRequestsPerSecond));
        Assert.Equal(900_000, order.P95Us, tolerance: 1_000);
        Assert.Equal(100_000, analysis.Steps[1].Stats.P95Us, tolerance: 100);
    }

    [Fact]
    public void Errors_are_grouped_by_step_and_kind_with_the_second_they_first_appeared()
    {
        var samples = new[]
        {
            Row(0, 0, 10), Row(0, 1, 0, timeouts: 1),
            Row(1, 0, 10, http500: 3), Row(1, 1, 5, okStatus: 200, connectionErrors: 1),
            Row(2, 0, 10, http500: 4), Row(2, 1, 5, okStatus: 200, timeouts: 2),
        };

        // The second step expects 201, so its 200 answers are errors too.
        var errors = RunAnalyzer.Analyze(Scenario(expectedStatusOfSecondStep: 201), samples, 300).Errors;

        Assert.Equal(
            [
                new ErrorGroup(1, "Order", ErrorKind.HttpError, 200, 10, 1),
                new ErrorGroup(0, "List", ErrorKind.HttpError, 500, 7, 1),
                new ErrorGroup(1, "Order", ErrorKind.Timeout, null, 3, 0),
                new ErrorGroup(1, "Order", ErrorKind.ConnectionError, null, 1, 1),
            ],
            errors);
    }

    [Fact]
    public void Thresholds_are_checked_against_the_whole_run()
    {
        var thresholds = new ScenarioThresholds { P95LatencyMs = 500, P99LatencyMs = 2000, MaxErrorRatePercent = 1 };
        var samples = new[] { Row(0, 0, 95, latencyMs: 100), Row(0, 1, 3, latencyMs: 900, http500: 2) };

        var analysis = RunAnalyzer.Analyze(Scenario(thresholds), samples, 300);

        Assert.Collection(
            analysis.Checks,
            c => Assert.Equal((ThresholdMetric.P95LatencyMs, 500.0, true), (c.Metric, c.Limit, c.Passed)),
            c => Assert.Equal((ThresholdMetric.P99LatencyMs, 2000.0, true), (c.Metric, c.Limit, c.Passed)),
            c => Assert.Equal((ThresholdMetric.ErrorRatePercent, 2.0, false), (c.Metric, c.Measured, c.Passed)));
        Assert.False(analysis.ThresholdsMet);
        Assert.Equal(RunVerdict.Failed, analysis.VerdictFor(completed: true, agentSaturated: false));
    }

    [Fact]
    public void A_step_limit_is_checked_against_that_step_alone()
    {
        // 95 of 100 requests are fast: the run as a whole is within its limit, the slow step is not within its own.
        var scenario = Scenario(new ScenarioThresholds { P95LatencyMs = 500 });
        scenario = scenario with
        {
            Steps = [scenario.Steps[0] with { Thresholds = new() { P95LatencyMs = 200, MaxErrorRatePercent = 0 } }, scenario.Steps[1] with { Thresholds = new() { P99LatencyMs = 1000 } }],
        };

        var analysis = RunAnalyzer.Analyze(scenario, [Row(0, 0, 96, latencyMs: 100), Row(0, 1, 4, latencyMs: 3000)], 300);

        Assert.Equal(
            [(null, ThresholdMetric.P95LatencyMs, true), ("List", ThresholdMetric.P95LatencyMs, true), ("List", ThresholdMetric.ErrorRatePercent, true), ("Order", ThresholdMetric.P99LatencyMs, false)],
            analysis.Checks.Select(c => (c.StepName, c.Metric, c.Passed)));
        Assert.Equal(3000, analysis.Checks[3].Measured, tolerance: 30);
        Assert.Equal(1, analysis.Checks[3].StepIndex);
        Assert.Equal(RunVerdict.Failed, analysis.VerdictFor(completed: true, agentSaturated: false));
    }

    [Fact]
    public void A_step_that_never_ran_does_not_meet_its_limits()
    {
        var scenario = Scenario();
        scenario = scenario with { Steps = [scenario.Steps[0], scenario.Steps[1] with { Thresholds = new() { P95LatencyMs = 500, MaxErrorRatePercent = 1 } }] };

        var checks = RunAnalyzer.Analyze(scenario, [Row(0, 0, 10), Row(0, 1, 0)], 300).Checks;

        Assert.Equal(2, checks.Count);
        Assert.All(checks, c => Assert.True(c is { NoData: true, Passed: false }));
    }

    [Fact]
    public void Only_a_completed_run_with_data_on_an_unsaturated_agent_gets_a_pass_or_fail()
    {
        var withData = RunAnalyzer.Analyze(Scenario(new ScenarioThresholds { P95LatencyMs = 500 }), [Row(0, 0, 10), Row(0, 1, 10)], 300);
        var empty = RunAnalyzer.Analyze(Scenario(new ScenarioThresholds { P95LatencyMs = 500 }), [], 300);

        Assert.Equal(RunVerdict.Passed, withData.VerdictFor(completed: true, agentSaturated: false));
        Assert.Equal(RunVerdict.Inconclusive, withData.VerdictFor(completed: false, agentSaturated: false));
        Assert.Equal(RunVerdict.Inconclusive, withData.VerdictFor(completed: true, agentSaturated: true));
        Assert.Equal(RunVerdict.Inconclusive, empty.VerdictFor(completed: true, agentSaturated: false));
        Assert.False(empty.HasData);
    }

    [Fact]
    public void Without_thresholds_a_completed_run_passes_with_no_checks()
    {
        var analysis = RunAnalyzer.Analyze(Scenario(), [Row(0, 0, 10, latencyMs: 5000), Row(0, 1, 10)], 300);

        Assert.Empty(analysis.Checks);
        Assert.Equal(RunVerdict.Passed, analysis.VerdictFor(completed: true, agentSaturated: false));
    }

    [Fact]
    public void Windows_cover_ten_seconds_and_a_short_last_window_is_dropped()
    {
        // 23 seconds: windows 0–9 and 10–19 are kept, 20–22 (3 s) is too short to judge.
        var samples = Enumerable.Range(0, 23).SelectMany(s => new[] { Row(s, 0, s < 10 ? 10 : 20, vus: s < 10 ? 4 : 6), Row(s, 1, 0, vus: s < 10 ? 4 : 6) });

        var windows = RunAnalyzer.Analyze(Scenario(), samples, 300).Capacity.Windows;

        Assert.Equal([(0, 10, 4.0, 10.0), (10, 10, 6.0, 20.0)], windows.Select(w => (w.StartSecond, w.Seconds, w.AverageVirtualUsers, w.RequestsPerSecond)));
    }

    [Fact]
    public void A_last_window_of_five_seconds_is_kept_and_idle_windows_are_skipped()
    {
        // 0–9 idle (no users, no requests), 10–19 busy, 20–24 busy (5 s).
        var samples = Enumerable.Range(0, 25).SelectMany(s => s < 10
            ? new[] { Row(s, 0, 0, vus: 0), Row(s, 1, 0, vus: 0) }
            : [Row(s, 0, 10), Row(s, 1, 10)]);

        var windows = RunAnalyzer.Analyze(Scenario(), samples, 300).Capacity.Windows;

        Assert.Equal([(10, 10), (20, 5)], windows.Select(w => (w.StartSecond, w.Seconds)));
    }

    [Fact]
    public void A_window_carries_its_own_merged_percentiles_and_its_dominant_error()
    {
        var samples = Enumerable.Range(0, 20).SelectMany(s => s < 10
            ? new[] { Row(s, 0, 10, latencyMs: 100), Row(s, 1, 10, latencyMs: 100) }
            : [Row(s, 0, 5, latencyMs: 2000, http500: 3), Row(s, 1, 30, latencyMs: 2000, timeouts: 1)]);

        var analysis = RunAnalyzer.Analyze(Scenario(new ScenarioThresholds { P95LatencyMs = 500 }), samples, 300);
        var windows = analysis.Capacity.Windows;

        Assert.Equal(100_000, windows[0].P95Us, tolerance: 100);
        Assert.Null(windows[0].TopError);
        Assert.Equal(2_000_000, windows[1].P95Us, tolerance: 2_000);
        Assert.Equal("HTTP 500", windows[1].TopError);
        Assert.Equal(100.0 * 4 / 39, windows[1].ErrorRatePercent, precision: 10);
        Assert.Equal([true, false], windows.Select(w => w.MeetsThresholds));
    }

    [Fact]
    public void Whole_scenario_rows_are_ignored_so_nothing_is_counted_twice()
    {
        var merged = Row(0, -1, 20);

        var overall = RunAnalyzer.Analyze(Scenario(), [Row(0, 0, 10), Row(0, 1, 10), merged], 300).Overall;

        Assert.Equal(20, overall.Requests);
    }

    [Fact]
    public void Responses_without_an_expected_value_count_as_errors_everywhere()
    {
        var rows = Enumerable.Range(0, 20).Select(second =>
        {
            var row = Row(second, 0, ok: 10);
            return second < 10 ? row : row with { Successes = 4, ExtractionErrors = 6 };
        });

        var analysis = RunAnalyzer.Analyze(Scenario(new ScenarioThresholds { MaxErrorRatePercent = 1 }), rows, 300);

        Assert.Equal((60, 60, 30.0), (analysis.Overall.ExtractionErrors, analysis.Overall.Errors, analysis.Overall.ErrorRatePercent));
        var error = Assert.Single(analysis.Errors);
        Assert.Equal((ErrorKind.ExtractionError, 60, 10), (error.Kind, error.Count, error.FirstSecond));
        Assert.False(analysis.ThresholdsMet);
        var window = analysis.Capacity.Windows[1];
        Assert.Equal((60, "responses without an expected value"), (window.Errors, window.TopError));
    }

    [Fact]
    public void The_open_model_measures_windows_by_their_planned_arrivals()
    {
        var scenario = Scenario(new ScenarioThresholds { P95LatencyMs = 500 }) with
        {
            LoadModel = LoadModel.Open,
            Stages = [new LoadStage(10, 0, 20), new LoadStage(10, 0, 20), new LoadStage(5, 0, 0)],
        };

        var analysis = RunAnalyzer.Analyze(scenario, Enumerable.Range(0, 26).Select(second => Row(second, 0, ok: 10)), 300);

        Assert.Equal([10, 20, 10], analysis.Capacity.Windows.Select(w => w.ArrivalsPerSecond!.Value)); // the third is 5 s of ramp-down
        Assert.Equal(new ArrivalStats(350, 260), analysis.Arrivals);
        Assert.Null(RunAnalyzer.Analyze(Scenario(), [Row(0, 0, ok: 1)], 300).Arrivals);
    }
}
