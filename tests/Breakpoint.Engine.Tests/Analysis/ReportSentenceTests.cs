using Breakpoint.Contracts.Scenarios;
using Breakpoint.Engine.Analysis;

namespace Breakpoint.Engine.Tests.Analysis;

public sealed class ReportSentenceTests
{
    private const string Host = "shop.example.com";
    private static readonly ScenarioThresholds Slo = new() { P95LatencyMs = 500, MaxErrorRatePercent = 1 };

    private static AnalysisWindow W(int index, double vus, int rps, long p95Ms, int errors = 0, string? topError = null) =>
        new(index * 10, 10, vus, rps * 10, errors, p95Ms * 1000, p95Ms * 1000) { TopError = topError };

    private static RunAnalysis Analysis(IReadOnlyList<AnalysisWindow> windows, ScenarioThresholds? thresholds, long requests = 1000, int rateCap = 1000)
    {
        var overall = new RunStats(requests, requests, 0, 0, 0, 0, 0, 60, 300, 200, 100_000, 200_000, 250_000, 400_000, 900_000, new Dictionary<int, long>());
        return new RunAnalysis(overall, [], [], [], CapacityAnalyzer.Analyze(windows, thresholds, rateCap));
    }

    [Fact]
    public void Capacity_point_and_breach_read_like_the_specification_template()
    {
        var analysis = Analysis(
            [W(0, 60, 120, 120), W(1, 180, 240, 450), W(2, 200, 250, 1900, errors: 75, topError: "HTTP 503"), W(3, 240, 248, 2400, errors: 90)],
            Slo);

        var sentence = ReportSentence.Build(analysis, Host, Slo);

        Assert.Equal(
            "shop.example.com handled up to ~180 virtual users (~240 req/s) with p95 under 500 ms and at most 1 % errors. "
            + "Above that, at ~200 virtual users, p95 rose to 1.9 s and 3 % of requests failed (mostly HTTP 503). "
            + "Throughput plateaued at ~250 req/s from ~180 virtual users: the target (or one of its dependencies) is saturated.",
            sentence);
    }

    [Fact]
    public void A_run_that_never_breached_says_so()
    {
        var sentence = ReportSentence.Build(Analysis([W(0, 10, 50, 100), W(1, 20, 100, 110)], Slo), Host, Slo);

        Assert.Equal(
            "shop.example.com handled up to ~20 virtual users (~100 req/s) with p95 under 500 ms and at most 1 % errors, and no sustained breach happened at the load tested.",
            sentence);
    }

    [Fact]
    public void A_breach_from_the_start_is_named_as_such()
    {
        var thresholds = new ScenarioThresholds { P95LatencyMs = 200, P99LatencyMs = 1000 };

        var sentence = ReportSentence.Build(Analysis([W(0, 10, 20, 800), W(1, 20, 21, 900)], thresholds), Host, thresholds);

        Assert.StartsWith("shop.example.com missed p95 under 200 ms and p99 under 1 s from the start: at ~10 virtual users, p95 rose to 800 ms.", sentence, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_thresholds_the_sentence_states_the_peak_and_that_there_is_no_verdict()
    {
        var sentence = ReportSentence.Build(Analysis([W(0, 10, 40, 100), W(1, 30, 120, 100)], null), Host, null);

        Assert.Equal(
            "shop.example.com reached ~30 virtual users (~120 req/s) with p95 250 ms over the whole run. No thresholds were set, so there is no pass/fail verdict.",
            sentence);
    }

    [Fact]
    public void Missed_step_limits_are_named_after_the_capacity()
    {
        static ThresholdCheck Check(string step, ThresholdMetric metric, double limit, double measured, bool passed = false, bool noData = false) =>
            new(metric, limit, measured, passed) { StepName = step, NoData = noData };
        var analysis = Analysis([W(0, 10, 50, 100), W(1, 20, 100, 110)], Slo) with
        {
            Checks =
            [
                new ThresholdCheck(ThresholdMetric.P95LatencyMs, 500, 110, true),
                Check("Home", ThresholdMetric.P95LatencyMs, 500, 90, passed: true),
                Check("Search", ThresholdMetric.P95LatencyMs, 500, 1200),
                Check("Search", ThresholdMetric.ErrorRatePercent, 0.5, 2),
                Check("Order", ThresholdMetric.P99LatencyMs, 500, 0, noData: true),
                Check("Pay", ThresholdMetric.P99LatencyMs, 500, 700),
            ],
        };

        Assert.EndsWith(
            "at the load tested. Limits of single steps were missed: Search (p95 1.2 s, limit 500 ms), Search (2 % errors, limit 0.5 %), Order (no requests) and 1 more.",
            ReportSentence.Build(analysis, Host, Slo),
            StringComparison.Ordinal);
    }

    [Fact]
    public void With_step_limits_only_there_is_a_verdict()
    {
        var analysis = Analysis([W(0, 10, 40, 100), W(1, 30, 120, 100)], null) with
        {
            Checks = [new ThresholdCheck(ThresholdMetric.P95LatencyMs, 500, 100, true) { StepName = "Home" }],
        };

        Assert.EndsWith("over the whole run. Every step stayed within its own limits.", ReportSentence.Build(analysis, Host, null), StringComparison.Ordinal);
    }

    [Fact]
    public void A_plateau_at_the_rate_cap_blames_the_cap_not_the_target()
    {
        var sentence = ReportSentence.Build(Analysis([W(0, 100, 290, 100), W(1, 150, 299, 100), W(2, 200, 300, 100)], Slo, rateCap: 300), Host, Slo);

        Assert.EndsWith("Throughput reached the platform's cap of 300 req/s, so the target may handle more than this run shows.", sentence, StringComparison.Ordinal);
    }

    [Fact]
    public void Hung_requests_and_empty_runs_get_their_own_wording()
    {
        var hung = ReportSentence.Build(Analysis([new AnalysisWindow(0, 10, 50, 0, 0, 0, 0), new AnalysisWindow(10, 10, 60, 0, 0, 0, 0)], Slo), Host, Slo);
        var empty = ReportSentence.Build(Analysis([], Slo, requests: 0), Host, Slo);

        Assert.Contains("at ~50 virtual users, requests stopped completing.", hung, StringComparison.Ordinal);
        Assert.Equal("No requests completed in this run, so there is nothing to analyse.", empty);
    }

    [Fact]
    public void A_single_window_is_too_short_for_an_estimate()
    {
        var sentence = ReportSentence.Build(Analysis([W(0, 10, 40, 900)], Slo), Host, Slo);

        Assert.StartsWith("The run was too short or too uneven", sentence, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(4_200, "4.2 ms")]
    [InlineData(480_400, "480 ms")]
    [InlineData(999_600, "1 s")]
    [InlineData(1_940_000, "1.9 s")]
    [InlineData(12_000_000, "12 s")]
    public void Latencies_are_written_for_people(long microseconds, string expected) =>
        Assert.Equal(expected, ReportSentence.Latency(microseconds));

    [Fact]
    public void The_open_model_speaks_of_new_users_per_second_and_of_those_not_served()
    {
        AnalysisWindow Open(int index, double arrivals, int rps, long p95Ms) => W(index, 200, rps, p95Ms) with { ArrivalsPerSecond = arrivals };
        var analysis = Analysis([Open(0, 7.5, 15, 120), Open(1, 60, 80, 1900), Open(2, 60, 80, 4000)], Slo) with { Arrivals = new ArrivalStats(1_200, 900) };

        var sentence = ReportSentence.Build(analysis, "Shop", Slo);

        Assert.StartsWith("Shop handled up to ~7.5 new users/s (~15 req/s) with", sentence, StringComparison.Ordinal);
        Assert.Contains("Above that, at ~60 new users/s, p95 rose to 1.9 s", sentence, StringComparison.Ordinal);
        Assert.EndsWith("Only 900 of the 1,200 planned users were served; the others were still waiting at the end.", sentence, StringComparison.Ordinal);
        Assert.DoesNotContain("virtual users", sentence, StringComparison.Ordinal);
    }

    [Fact]
    public void Users_still_on_their_way_at_the_end_are_not_worth_a_sentence() =>
        Assert.DoesNotContain(
            "planned users",
            ReportSentence.Build(Analysis([W(0, 60, 120, 120), W(1, 60, 120, 120)], Slo) with { Arrivals = new ArrivalStats(1_200, 1_150) }, "Shop", Slo),
            StringComparison.Ordinal);
}
