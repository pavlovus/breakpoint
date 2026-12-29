namespace Breakpoint.Engine.Analysis;

public enum ComparedMetric
{
    P50Ms,
    P95Ms,
    P99Ms,
    RequestsPerSecond,
    ErrorRatePercent,
}

/// <summary>The numbers of one run (or one step of it) that a comparison looks at (FR-09 AC2).</summary>
public sealed record ComparedValues(double P50Ms, double P95Ms, double P99Ms, double RequestsPerSecond, double ErrorRatePercent);

/// <summary>
/// One metric, baseline vs compared run. <see cref="ChangePercent"/> is relative to the baseline (null when the
/// baseline is 0: no relative change exists); <see cref="Regression"/>/<see cref="Improvement"/> = worse/better by
/// more than <see cref="RunComparison.ThresholdPercent"/>.
/// </summary>
public sealed record MetricChange(ComparedMetric Metric, double Baseline, double Current, double? ChangePercent, bool Regression, bool Improvement);

/// <summary>A step by name; <see cref="Changes"/> is null when the step exists in only one of the runs.</summary>
public sealed record StepChange(string Name, bool InBaseline, bool InCurrent, IReadOnlyList<MetricChange>? Changes);

/// <summary>
/// Baseline comparison (FR-09, ADR-039). Higher latency or error rate is worse, lower throughput is worse. A run is
/// compared as a whole and step by step; steps are matched by name (and, for repeated names, by occurrence), so an
/// edited scenario still compares the steps both runs share.
/// </summary>
public static class RunComparison
{
    /// <summary>Changes within ±10 % are noise between two runs on shared infrastructure (§23).</summary>
    public const double ThresholdPercent = 10;

    /// <summary>From an error-free baseline, this error rate (%) or more is a regression.</summary>
    public const double NewErrorRatePercent = 0.1;

    public static IReadOnlyList<MetricChange> Compare(ComparedValues baseline, ComparedValues current)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(current);
        return
        [
            Change(ComparedMetric.P50Ms, baseline.P50Ms, current.P50Ms),
            Change(ComparedMetric.P95Ms, baseline.P95Ms, current.P95Ms),
            Change(ComparedMetric.P99Ms, baseline.P99Ms, current.P99Ms),
            Change(ComparedMetric.RequestsPerSecond, baseline.RequestsPerSecond, current.RequestsPerSecond),
            Change(ComparedMetric.ErrorRatePercent, baseline.ErrorRatePercent, current.ErrorRatePercent),
        ];
    }

    /// <summary>The current run's steps in their order, then the steps only the baseline had.</summary>
    public static IReadOnlyList<StepChange> CompareSteps(
        IReadOnlyList<(string Name, ComparedValues Values)> baseline, IReadOnlyList<(string Name, ComparedValues Values)> current)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(current);
        var baselineKeys = Keyed(baseline);
        var currentKeys = Keyed(current);
        var matched = new HashSet<(string, int)>();
        var result = new List<StepChange>();
        foreach (var (key, values) in currentKeys)
        {
            var found = baselineKeys.FirstOrDefault(b => b.Key == key);
            if (found.Values is null)
            {
                result.Add(new StepChange(key.Name, InBaseline: false, InCurrent: true, Changes: null));
                continue;
            }

            matched.Add(key);
            result.Add(new StepChange(key.Name, InBaseline: true, InCurrent: true, Compare(found.Values, values)));
        }

        result.AddRange(baselineKeys.Where(b => !matched.Contains(b.Key)).Select(b => new StepChange(b.Key.Name, InBaseline: true, InCurrent: false, Changes: null)));
        return result;
    }

    public static MetricChange Change(ComparedMetric metric, double baseline, double current)
    {
        var higherIsWorse = metric != ComparedMetric.RequestsPerSecond;
        if (baseline == 0)
        {
            // No relative change from zero. New errors are the one case that still has a clear meaning.
            var newErrors = metric == ComparedMetric.ErrorRatePercent && current >= NewErrorRatePercent;
            return new MetricChange(metric, baseline, current, null, newErrors, Improvement: false);
        }

        var change = (current - baseline) / baseline * 100;
        var worse = higherIsWorse ? change > ThresholdPercent : change < -ThresholdPercent;
        var better = higherIsWorse ? change < -ThresholdPercent : change > ThresholdPercent;
        return new MetricChange(metric, baseline, current, Math.Round(change, 1), worse, better);
    }

    /// <summary>
    /// The CI gate's own limit (FR-09 AC3), stricter or looser than <see cref="ThresholdPercent"/>. Compares exact
    /// values, not the rounded change; a baseline of 0 has nothing to be slower than.
    /// </summary>
    public static bool IsWithin(double baseline, double current, double maxRegressionPercent) =>
        baseline <= 0 || (current - baseline) / baseline * 100 <= maxRegressionPercent;

    /// <summary>("Search", 0), ("Search", 1), ... so repeated step names pair up in order.</summary>
    private static List<((string Name, int Occurrence) Key, ComparedValues Values)> Keyed(IReadOnlyList<(string Name, ComparedValues Values)> steps)
    {
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        var keyed = new List<((string, int), ComparedValues)>(steps.Count);
        foreach (var (name, values) in steps)
        {
            var occurrence = seen.TryGetValue(name, out var n) ? n : 0;
            seen[name] = occurrence + 1;
            keyed.Add(((name, occurrence), values));
        }

        return keyed;
    }
}
