using Breakpoint.Engine.Analysis;

namespace Breakpoint.Engine.Tests.Analysis;

public sealed class RunComparisonTests
{
    private static readonly ComparedValues Base = new(P50Ms: 80, P95Ms: 200, P99Ms: 400, RequestsPerSecond: 100, ErrorRatePercent: 1);

    [Theory]
    [InlineData(ComparedMetric.P95Ms, 200, 230, 15.0, true, false)] // slower by 15 %
    [InlineData(ComparedMetric.P95Ms, 200, 220, 10.0, false, false)] // exactly 10 %: still noise
    [InlineData(ComparedMetric.P95Ms, 200, 170, -15.0, false, true)] // faster
    [InlineData(ComparedMetric.RequestsPerSecond, 100, 85, -15.0, true, false)] // less throughput is worse
    [InlineData(ComparedMetric.RequestsPerSecond, 100, 120, 20.0, false, true)]
    [InlineData(ComparedMetric.ErrorRatePercent, 1, 1.5, 50.0, true, false)]
    [InlineData(ComparedMetric.ErrorRatePercent, 2, 0.5, -75.0, false, true)]
    [InlineData(ComparedMetric.P99Ms, 300, 300.0001, 0.0, false, false)]
    public void A_change_beyond_10_percent_in_the_bad_direction_is_a_regression(
        ComparedMetric metric, double baseline, double current, double changePercent, bool regression, bool improvement)
    {
        var change = RunComparison.Change(metric, baseline, current);

        Assert.Equal(new MetricChange(metric, baseline, current, changePercent, regression, improvement), change);
    }

    [Theory]
    [InlineData(ComparedMetric.ErrorRatePercent, 0.0, false)]
    [InlineData(ComparedMetric.ErrorRatePercent, 0.05, false)]
    [InlineData(ComparedMetric.ErrorRatePercent, 0.1, true)] // new errors from an error-free baseline
    [InlineData(ComparedMetric.P95Ms, 500.0, false)] // a baseline without requests has no latency to compare with
    [InlineData(ComparedMetric.RequestsPerSecond, 50.0, false)]
    public void From_a_zero_baseline_there_is_no_relative_change(ComparedMetric metric, double current, bool regression)
    {
        var change = RunComparison.Change(metric, 0, current);

        Assert.Null(change.ChangePercent);
        Assert.Equal((regression, false), (change.Regression, change.Improvement));
    }

    [Fact]
    public void A_whole_run_compares_every_metric_in_a_fixed_order()
    {
        var changes = RunComparison.Compare(Base, Base with { P95Ms = 300, RequestsPerSecond = 80 });

        Assert.Equal(
            [ComparedMetric.P50Ms, ComparedMetric.P95Ms, ComparedMetric.P99Ms, ComparedMetric.RequestsPerSecond, ComparedMetric.ErrorRatePercent],
            changes.Select(c => c.Metric));
        Assert.Equal([ComparedMetric.P95Ms, ComparedMetric.RequestsPerSecond], changes.Where(c => c.Regression).Select(c => c.Metric));
        Assert.Equal(50.0, changes[1].ChangePercent);
        Assert.Equal(-20.0, changes[3].ChangePercent);
    }

    [Fact]
    public void Steps_pair_up_by_name_and_unmatched_ones_are_listed_on_their_side()
    {
        var slower = Base with { P95Ms = 400 };
        var changes = RunComparison.CompareSteps(
            [("List", Base), ("Search", Base), ("Old checkout", Base)],
            [("Search", slower), ("List", Base), ("Checkout", Base)]);

        Assert.Equal(
            [("Search", true, true), ("List", true, true), ("Checkout", false, true), ("Old checkout", true, false)],
            changes.Select(c => (c.Name, c.InBaseline, c.InCurrent)));
        Assert.True(changes[0].Changes!.Single(c => c.Metric == ComparedMetric.P95Ms).Regression);
        Assert.DoesNotContain(changes[1].Changes!, c => c.Regression);
        Assert.Null(changes[2].Changes);
        Assert.Null(changes[3].Changes);
    }

    [Theory]
    [InlineData(100, 115, 15, true)] // exactly at the limit
    [InlineData(100, 115.1, 15, false)]
    [InlineData(100, 60, 0, true)] // faster never fails
    [InlineData(100, 100.04, 0, false)] // exact values, although the change is shown as 0.0 %
    [InlineData(0, 500, 10, true)] // nothing to compare with
    public void The_gate_limit_is_inclusive_and_uses_exact_values(double baseline, double current, double limit, bool within) =>
        Assert.Equal(within, RunComparison.IsWithin(baseline, current, limit));

    [Fact]
    public void Repeated_step_names_pair_up_in_order()
    {
        var first = Base with { P95Ms = 100 };
        var second = Base with { P95Ms = 1000 };
        var changes = RunComparison.CompareSteps([("Get", first), ("Get", second)], [("Get", first), ("Get", second), ("Get", second)]);

        Assert.Equal(3, changes.Count);
        Assert.All(changes.Take(2), c => Assert.All(c.Changes!, m => Assert.Equal(0.0, m.ChangePercent)));
        Assert.Equal((false, true), (changes[2].InBaseline, changes[2].InCurrent));
    }
}
