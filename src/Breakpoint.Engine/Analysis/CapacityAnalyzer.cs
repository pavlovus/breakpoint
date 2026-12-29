using Breakpoint.Contracts.Scenarios;

namespace Breakpoint.Engine.Analysis;

/// <summary>
/// Ten seconds of a run, all steps together (§11). Latencies in µs from the window's merged histogram,
/// never averaged from per-second percentiles.
/// </summary>
public sealed record AnalysisWindow(int StartSecond, int Seconds, double AverageVirtualUsers, int Requests, int Errors, long P95Us, long P99Us)
{
    /// <summary>The most frequent error in the window ("HTTP 503", "timeouts", ...), for the report sentence.</summary>
    public string? TopError { get; init; }

    /// <summary>Open model only: the planned new users per second, averaged over the window (ADR-051).</summary>
    public double? ArrivalsPerSecond { get; init; }

    /// <summary>What the scenario varies, and so what capacity is measured in: new users/s, or virtual users.</summary>
    public double Load => ArrivalsPerSecond ?? AverageVirtualUsers;

    /// <summary>Null when the scenario has no thresholds: there is nothing to meet.</summary>
    public bool? MeetsThresholds { get; init; }

    public double RequestsPerSecond => Seconds == 0 ? 0 : (double)Requests / Seconds;

    public double ErrorRatePercent => Requests == 0 ? 0 : 100.0 * Errors / Requests;
}

/// <summary>
/// Throughput stopped growing while the load (<see cref="AnalysisWindow.Load"/>) kept growing (§11): from
/// <c>FromLoad</c> to <c>ToLoad</c> it stayed at about <c>PlateauRequestsPerSecond</c>. <c>AtRateCap</c>: the plateau is the
/// platform's own request-rate cap (<c>RateCap</c>), not the target's limit.
/// </summary>
public sealed record SaturationHint(
    double PlateauRequestsPerSecond, double FromLoad, double ToLoad, int FromSecond, bool AtRateCap, int RateCap);

/// <summary>
/// <c>Windows</c>: the input, judged against the thresholds. <c>CapacityPoint</c>: the highest-load window that met
/// the thresholds before the first sustained breach. <c>FirstBreach</c>: the first of ≥ 2 consecutive windows that
/// missed them.
/// </summary>
public sealed record CapacityResult(
    IReadOnlyList<AnalysisWindow> Windows, AnalysisWindow? CapacityPoint, AnalysisWindow? FirstBreach, SaturationHint? Saturation);

/// <summary>
/// The capacity heuristic of §11: where did the target stop meeting its thresholds, and did throughput
/// plateau? An estimate over 10-second windows, and labelled as one in the UI.
/// </summary>
public static class CapacityAnalyzer
{
    public const int WindowSeconds = 10;

    /// <summary>A window with fewer seconds of data than this is too short to judge and is dropped.</summary>
    public const int MinWindowSeconds = 5;

    /// <summary>One bad window is a spike; this many in a row is a breach.</summary>
    public const int ConsecutiveWindowsForBreach = 2;

    /// <summary>The load must grow by at least this factor across the plateau ...</summary>
    public const double PlateauLoadGrowth = 1.3;

    /// <summary>... while requests/s stay below this factor of the plateau's start.</summary>
    public const double PlateauThroughputGrowth = 1.05;

    /// <summary>A plateau at this share of the rate cap is the cap, not the target.</summary>
    public const double RateCapShare = 0.95;

    public static CapacityResult Analyze(IReadOnlyList<AnalysisWindow> windows, ScenarioThresholds? thresholds, int maxRequestsPerSecond)
    {
        ArgumentNullException.ThrowIfNull(windows);
        var judged = windows.Select(w => w with { MeetsThresholds = Judge(w, thresholds) }).ToList();

        AnalysisWindow? capacity = null, breach = null;
        if (judged.Any(w => w.MeetsThresholds is not null))
        {
            int? breachIndex = null;
            for (var i = 0; i + ConsecutiveWindowsForBreach <= judged.Count; i++)
            {
                if (judged.Skip(i).Take(ConsecutiveWindowsForBreach).All(w => w.MeetsThresholds == false))
                {
                    breachIndex = i;
                    break;
                }
            }

            // On equal load the later window wins: it held that load for longer.
            capacity = judged.Take(breachIndex ?? judged.Count)
                .Where(w => w.MeetsThresholds == true)
                .MaxBy(w => (w.Load, w.RequestsPerSecond, w.StartSecond));
            breach = breachIndex is { } b ? judged[b] : null;
        }

        return new CapacityResult(judged, capacity, breach, FindPlateau(judged, maxRequestsPerSecond));
    }

    /// <summary>
    /// p95 (and p99) at or below their limits and the error rate at or below its limit. A window where virtual
    /// users were active but nothing completed is a miss: everything hung.
    /// </summary>
    public static bool? Judge(AnalysisWindow window, ScenarioThresholds? thresholds)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (thresholds is null || (thresholds.P95LatencyMs is null && thresholds.P99LatencyMs is null && thresholds.MaxErrorRatePercent is null))
        {
            return null;
        }

        if (window.Requests == 0)
        {
            return false;
        }

        return (thresholds.P95LatencyMs is not { } p95 || window.P95Us <= p95 * 1000)
            && (thresholds.P99LatencyMs is not { } p99 || window.P99Us <= p99 * 1000)
            && (thresholds.MaxErrorRatePercent is not { } errors || window.ErrorRatePercent <= errors);
    }

    /// <summary>
    /// The earliest window <c>i</c> for which a later window has ≥ 1.3 × its load while every window in
    /// between (and that one) has at least its load and &lt; 1.05 × its requests/s. In a closed model
    /// throughput grows with users until something saturates (Little's law), and in an open model it follows the arrivals,
    /// so this is the bend.
    /// </summary>
    private static SaturationHint? FindPlateau(List<AnalysisWindow> windows, int maxRequestsPerSecond)
    {
        for (var i = 0; i < windows.Count; i++)
        {
            var start = windows[i];
            if (start.Load <= 0 || start.RequestsPerSecond <= 0)
            {
                continue;
            }

            // Follow the plateau as far as it goes, so the hint names its whole range.
            var plateau = start.RequestsPerSecond;
            var toLoad = start.Load;
            var grew = false;
            for (var j = i + 1; j < windows.Count; j++)
            {
                var next = windows[j];
                if (next.Load < start.Load
                    || next.RequestsPerSecond >= start.RequestsPerSecond * PlateauThroughputGrowth)
                {
                    break;
                }

                plateau = Math.Max(plateau, next.RequestsPerSecond);
                toLoad = Math.Max(toLoad, next.Load);
                grew |= next.Load >= start.Load * PlateauLoadGrowth;
            }

            if (grew)
            {
                return new SaturationHint(
                    plateau, start.Load, toLoad, start.StartSecond, plateau >= maxRequestsPerSecond * RateCapShare, maxRequestsPerSecond);
            }
        }

        return null;
    }
}
