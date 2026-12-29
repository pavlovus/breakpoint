using System.Globalization;
using Breakpoint.Contracts.Scenarios;

namespace Breakpoint.Engine.Analysis;

/// <summary>
/// The first thing on the report (§11, §12.2): what the run means, in one or two sentences a manager can read,
/// e.g. "shop.example.com handled up to ~180 virtual users (~240 req/s) with p95 under 500 ms. Above that, at
/// ~200 virtual users, p95 rose to 1.9 s and 3 % of requests failed (mostly HTTP 503)."
/// </summary>
public static class ReportSentence
{
    private const int MaxMissedLimits = 3;
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    public static string Build(RunAnalysis analysis, string targetName, ScenarioThresholds? thresholds)
    {
        ArgumentNullException.ThrowIfNull(analysis);
        if (!analysis.HasData)
        {
            return "No requests completed in this run, so there is nothing to analyse.";
        }

        var capacity = analysis.Capacity;
        var conditions = Conditions(thresholds);
        string sentence;
        if (conditions is null)
        {
            var peak = capacity.Windows.MaxBy(w => (w.Load, w.RequestsPerSecond));
            var reached = peak is null
                ? $"~{Count(analysis.Overall.PeakVirtualUsers)} virtual users (~{Count(analysis.Overall.AverageRequestsPerSecond)} req/s)"
                : Load(peak);
            sentence = $"{targetName} reached {reached} with p95 {Latency(analysis.Overall.P95Us)} over the whole run.";
            if (analysis.Checks.Count == 0)
            {
                sentence += " No thresholds were set, so there is no pass/fail verdict.";
            }
            else if (analysis.ThresholdsMet)
            {
                sentence += " Every step stayed within its own limits.";
            }
        }
        else if (capacity.CapacityPoint is { } point && capacity.FirstBreach is { } breach)
        {
            sentence = $"{targetName} handled up to {Load(point)} with {conditions}. Above that, at {Users(breach)}, {Breach(breach, thresholds!)}.";
        }
        else if (capacity.CapacityPoint is { } held)
        {
            sentence = $"{targetName} handled up to {Load(held)} with {conditions}, and no sustained breach happened at the load tested.";
        }
        else if (capacity.FirstBreach is { } early)
        {
            sentence = $"{targetName} missed {conditions} from the start: at {Users(early)}, {Breach(early, thresholds!)}.";
        }
        else
        {
            sentence = "The run was too short or too uneven for a capacity estimate (it needs at least two 10-second windows in a row).";
        }

        // The capacity above is judged by the limits of the whole run; a step can miss its own without them noticing.
        var missed = analysis.Checks.Where(c => c.StepName is not null && !c.Passed).ToList();
        if (missed.Count > 0)
        {
            var more = missed.Count > MaxMissedLimits ? $" and {missed.Count - MaxMissedLimits} more" : string.Empty;
            sentence += $" Limits of single steps were missed: {string.Join(", ", missed.Take(MaxMissedLimits).Select(Missed))}{more}.";
        }

        if (capacity.Saturation is { } saturation)
        {
            sentence += saturation.AtRateCap
                ? $" Throughput reached the platform's cap of {saturation.RateCap} req/s, so the target may handle more than this run shows."
                : $" Throughput plateaued at ~{Count(saturation.PlateauRequestsPerSecond)} req/s from {Users(saturation.FromLoad, analysis.Arrivals is not null)}: the target (or one of its dependencies) is saturated.";
        }

        // Within 5 % is what is on its way at any moment; more means users were left waiting.
        if (analysis.Arrivals is { } arrivals && arrivals.Served < arrivals.Planned * 0.95)
        {
            sentence += $" Only {arrivals.Served.ToString("N0", Invariant)} of the {arrivals.Planned.ToString("N0", Invariant)} planned users were served; the others were still waiting at the end.";
        }

        return sentence;
    }

    /// <summary>"480 ms", "1.9 s", "4.2 ms" (latency in µs).</summary>
    public static string Latency(long microseconds)
    {
        var ms = microseconds / 1000.0;
        return ms switch
        {
            // 999.6 ms would print as "1000 ms".
            >= 999.5 => string.Create(Invariant, $"{ms / 1000:0.#} s"),
            >= 10 => string.Create(Invariant, $"{ms:0} ms"),
            _ => string.Create(Invariant, $"{ms:0.#} ms"),
        };
    }

    /// <summary>"Search (p95 1.2 s, limit 500 ms)".</summary>
    private static string Missed(ThresholdCheck check) => check.NoData
        ? $"{check.StepName} (no requests)"
        : check.Metric switch
        {
            ThresholdMetric.ErrorRatePercent => $"{check.StepName} ({Percent(check.Measured)} % errors, limit {Percent(check.Limit)} %)",
            ThresholdMetric.P99LatencyMs => $"{check.StepName} (p99 {LatencyMs(check.Measured)}, limit {LatencyMs(check.Limit)})",
            _ => $"{check.StepName} (p95 {LatencyMs(check.Measured)}, limit {LatencyMs(check.Limit)})",
        };

    private static string Load(AnalysisWindow window) =>
        $"{Users(window)} (~{Count(window.RequestsPerSecond)} req/s)";

    private static string Users(AnalysisWindow window) => Users(window.Load, window.ArrivalsPerSecond is not null);

    private static string Users(double load, bool open) =>
        open ? $"~{(load < 10 ? load.ToString("0.#", Invariant) : Count(load))} new users/s" : $"~{Count(load)} virtual users";

    private static string Count(double value) => Math.Round(value, MidpointRounding.AwayFromZero).ToString("0", Invariant);

    private static string Percent(double value) => value.ToString(value < 10 ? "0.#" : "0", Invariant);

    private static string LatencyMs(double ms) => Latency((long)Math.Round(ms * 1000));

    /// <summary>"p95 under 500 ms, p99 under 2 s and under 1 % errors"; null without thresholds.</summary>
    private static string? Conditions(ScenarioThresholds? thresholds)
    {
        var parts = new List<string>();
        if (thresholds?.P95LatencyMs is { } p95)
        {
            parts.Add($"p95 under {LatencyMs(p95)}");
        }

        if (thresholds?.P99LatencyMs is { } p99)
        {
            parts.Add($"p99 under {LatencyMs(p99)}");
        }

        if (thresholds?.MaxErrorRatePercent is { } errors)
        {
            parts.Add(errors == 0 ? "no errors" : $"at most {Percent(errors)} % errors");
        }

        return parts.Count switch
        {
            0 => null,
            1 => parts[0],
            _ => $"{string.Join(", ", parts[..^1])} and {parts[^1]}",
        };
    }

    /// <summary>What went wrong in the breaching window: every threshold it missed, with the measured value.</summary>
    private static string Breach(AnalysisWindow window, ScenarioThresholds thresholds)
    {
        if (window.Requests == 0)
        {
            return "requests stopped completing";
        }

        var parts = new List<string>();
        if (thresholds.P95LatencyMs is { } p95 && window.P95Us > p95 * 1000)
        {
            parts.Add($"p95 rose to {Latency(window.P95Us)}");
        }

        if (thresholds.P99LatencyMs is { } p99 && window.P99Us > p99 * 1000)
        {
            parts.Add($"p99 rose to {Latency(window.P99Us)}");
        }

        if (thresholds.MaxErrorRatePercent is { } errors && window.ErrorRatePercent > errors)
        {
            var cause = window.TopError is { } top ? $" (mostly {top})" : string.Empty;
            parts.Add($"{Percent(window.ErrorRatePercent)} % of requests failed{cause}");
        }

        return string.Join(" and ", parts);
    }
}
