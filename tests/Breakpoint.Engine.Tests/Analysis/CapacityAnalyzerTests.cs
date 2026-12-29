using Breakpoint.Contracts.Scenarios;
using Breakpoint.Engine.Analysis;

namespace Breakpoint.Engine.Tests.Analysis;

/// <summary>§11 heuristic on synthetic series: clean pass, early breach, single spike, plateau.</summary>
public sealed class CapacityAnalyzerTests
{
    private static readonly ScenarioThresholds P95Under500 = new() { P95LatencyMs = 500 };

    /// <summary>A 10 s window at <paramref name="vus"/> users and <paramref name="rps"/> requests/s.</summary>
    private static AnalysisWindow W(int index, double vus, int rps, long p95Ms, int errors = 0, long? p99Ms = null) =>
        new(index * 10, 10, vus, rps * 10, errors, p95Ms * 1000, (p99Ms ?? p95Ms) * 1000);

    [Fact]
    public void A_run_that_always_meets_the_thresholds_has_its_peak_as_the_capacity_point_and_no_breach()
    {
        var result = CapacityAnalyzer.Analyze([W(0, 10, 40, 100), W(1, 30, 120, 110), W(2, 50, 200, 120)], P95Under500, 300);

        Assert.Equal(20, result.CapacityPoint!.StartSecond);
        Assert.Null(result.FirstBreach);
        Assert.Null(result.Saturation);
        Assert.All(result.Windows, w => Assert.True(w.MeetsThresholds));
    }

    [Fact]
    public void The_capacity_point_is_the_last_good_load_before_two_bad_windows_in_a_row()
    {
        var result = CapacityAnalyzer.Analyze(
            [W(0, 20, 80, 100), W(1, 60, 240, 300), W(2, 100, 300, 700), W(3, 140, 290, 1900), W(4, 180, 280, 2500)],
            P95Under500,
            1000);

        Assert.Equal(10, result.CapacityPoint!.StartSecond);
        Assert.Equal(60, result.CapacityPoint.AverageVirtualUsers);
        Assert.Equal(20, result.FirstBreach!.StartSecond);
        Assert.Equal([true, true, false, false, false], result.Windows.Select(w => w.MeetsThresholds));
    }

    [Fact]
    public void On_equal_load_the_later_good_window_is_the_capacity_point()
    {
        var result = CapacityAnalyzer.Analyze([W(0, 50, 200, 100), W(1, 50, 200, 100), W(2, 50, 200, 100)], P95Under500, 1000);

        Assert.Equal(20, result.CapacityPoint!.StartSecond);
    }

    [Fact]
    public void A_breach_from_the_first_window_leaves_no_capacity_point()
    {
        var result = CapacityAnalyzer.Analyze([W(0, 10, 10, 900), W(1, 20, 12, 1200), W(2, 30, 12, 1500)], P95Under500, 300);

        Assert.Null(result.CapacityPoint);
        Assert.Equal(0, result.FirstBreach!.StartSecond);
    }

    [Fact]
    public void A_single_bad_window_is_a_spike_not_a_breach()
    {
        var result = CapacityAnalyzer.Analyze(
            [W(0, 10, 40, 100), W(1, 20, 80, 900), W(2, 30, 120, 120), W(3, 40, 160, 130)], P95Under500, 300);

        Assert.Null(result.FirstBreach);
        Assert.Equal(30, result.CapacityPoint!.StartSecond);
        Assert.False(result.Windows[1].MeetsThresholds);
    }

    [Fact]
    public void A_good_window_after_the_breach_does_not_move_the_capacity_point()
    {
        // Load drops after the breach (e.g. a ramp down) and latency recovers: still capacity at 50 users.
        var result = CapacityAnalyzer.Analyze(
            [W(0, 50, 200, 200), W(1, 100, 210, 900), W(2, 120, 205, 1100), W(3, 150, 300, 100)], P95Under500, 1000);

        Assert.Equal(0, result.CapacityPoint!.StartSecond);
        Assert.Equal(10, result.FirstBreach!.StartSecond);
    }

    [Fact]
    public void Error_rate_and_p99_thresholds_are_judged_too()
    {
        var thresholds = new ScenarioThresholds { P99LatencyMs = 1000, MaxErrorRatePercent = 1 };

        Assert.True(CapacityAnalyzer.Judge(W(0, 10, 100, 900, errors: 10, p99Ms: 1000), thresholds)); // 1 % errors, p99 = limit
        Assert.False(CapacityAnalyzer.Judge(W(0, 10, 100, 900, errors: 11), thresholds));            // 1.1 % errors
        Assert.False(CapacityAnalyzer.Judge(W(0, 10, 100, 100, p99Ms: 1001), thresholds));
    }

    [Fact]
    public void A_window_with_users_but_no_completed_request_misses_the_thresholds()
    {
        Assert.False(CapacityAnalyzer.Judge(new AnalysisWindow(0, 10, 50, 0, 0, 0, 0), P95Under500));
    }

    [Fact]
    public void Without_thresholds_nothing_is_judged_and_there_is_no_capacity_point()
    {
        var result = CapacityAnalyzer.Analyze([W(0, 10, 40, 100), W(1, 20, 80, 5000)], new ScenarioThresholds(), 300);

        Assert.All(result.Windows, w => Assert.Null(w.MeetsThresholds));
        Assert.Null(result.CapacityPoint);
        Assert.Null(result.FirstBreach);
    }

    [Fact]
    public void Throughput_that_stops_growing_while_users_grow_is_a_plateau()
    {
        var result = CapacityAnalyzer.Analyze(
            [W(0, 20, 100, 100), W(1, 40, 200, 150), W(2, 60, 250, 300), W(3, 80, 255, 600), W(4, 100, 252, 900)], P95Under500, 300);

        var hint = result.Saturation!;
        Assert.Equal(20, hint.FromSecond);
        Assert.Equal(60, hint.FromLoad);
        Assert.Equal(100, hint.ToLoad);
        Assert.Equal(255, hint.PlateauRequestsPerSecond);
        Assert.False(hint.AtRateCap);
    }

    [Fact]
    public void Throughput_that_grows_with_users_is_no_plateau()
    {
        var result = CapacityAnalyzer.Analyze(
            [W(0, 20, 100, 100), W(1, 40, 200, 100), W(2, 60, 300, 100), W(3, 80, 400, 100)], P95Under500, 1000);

        Assert.Null(result.Saturation);
    }

    [Fact]
    public void A_steady_load_is_no_plateau()
    {
        var result = CapacityAnalyzer.Analyze([W(0, 50, 200, 100), W(1, 50, 201, 100), W(2, 51, 199, 100)], P95Under500, 1000);

        Assert.Null(result.Saturation);
    }

    [Fact]
    public void Users_growing_less_than_30_percent_across_a_flat_stretch_is_no_plateau()
    {
        var result = CapacityAnalyzer.Analyze([W(0, 100, 250, 100), W(1, 110, 252, 100), W(2, 125, 251, 100)], P95Under500, 1000);

        Assert.Null(result.Saturation);
    }

    [Fact]
    public void A_plateau_at_the_rate_cap_is_reported_as_the_cap()
    {
        var result = CapacityAnalyzer.Analyze([W(0, 100, 290, 100), W(1, 150, 299, 100), W(2, 200, 300, 100)], P95Under500, 300);

        Assert.True(result.Saturation!.AtRateCap);
        Assert.Equal(300, result.Saturation.RateCap);
    }

    [Fact]
    public void In_the_open_model_load_is_the_arrival_rate_not_the_users_in_progress()
    {
        // The users pile up exactly when the target gets slow, so they must not count as "more load handled".
        AnalysisWindow Open(int index, double arrivals, double vus, int rps, long p95Ms) => W(index, vus, rps, p95Ms) with { ArrivalsPerSecond = arrivals };

        var result = CapacityAnalyzer.Analyze(
            [Open(0, 20, 4, 20, 200), Open(1, 40, 8, 40, 210), Open(2, 40, 30, 40, 450), Open(3, 60, 200, 41, 4000), Open(4, 60, 200, 41, 9000)],
            P95Under500,
            300);

        Assert.Equal(20, result.CapacityPoint!.StartSecond);
        Assert.Equal(30, result.FirstBreach!.StartSecond);
        Assert.Equal((40, 60, 41), (result.Saturation!.FromLoad, result.Saturation.ToLoad, result.Saturation.PlateauRequestsPerSecond));
    }
}
