using Breakpoint.Contracts.Scenarios;
using Breakpoint.Engine.Execution;
using Breakpoint.Engine.Metrics;

namespace Breakpoint.Engine.Analysis;

/// <summary>One step during one second of a run, as stored by the control plane (encoded histogram in µs).</summary>
public sealed record SecondSample
{
    public required int Second { get; init; }

    public required int StepIndex { get; init; }

    public int ActiveVirtualUsers { get; init; }

    public int Requests { get; init; }

    public int Successes { get; init; }

    public int HttpErrors { get; init; }

    public int Timeouts { get; init; }

    public int ConnectionErrors { get; init; }

    public int BodyTooLarge { get; init; }

    public int ExtractionErrors { get; init; }

    /// <summary>The one definition of an error, for totals and windows alike.</summary>
    public int Errors => HttpErrors + Timeouts + ConnectionErrors + ExtractionErrors;

    public IReadOnlyDictionary<int, int> StatusCodes { get; init; } = new Dictionary<int, int>();

    public ReadOnlyMemory<byte> Histogram { get; init; }
}

public enum RunVerdict
{
    Passed,
    Failed,
    Inconclusive,
}

public enum ErrorKind
{
    HttpError,
    Timeout,
    ConnectionError,

    /// <summary>The expected status, but without a value a later step needs (F-16).</summary>
    ExtractionError,
}

public enum ThresholdMetric
{
    P95LatencyMs,
    P99LatencyMs,
    ErrorRatePercent,
}

/// <summary>
/// Totals of the whole run or of one step. Errors = HTTP errors + timeouts + connection errors + extraction errors; a body that hit
/// the read cap is a success with a flag. Latencies in µs; <c>Seconds</c> = seconds with data.
/// </summary>
public sealed record RunStats(
    long Requests,
    long Successes,
    long HttpErrors,
    long Timeouts,
    long ConnectionErrors,
    long BodyTooLarge,
    long ExtractionErrors,
    int Seconds,
    int MaxRequestsPerSecond,
    int PeakVirtualUsers,
    long P50Us,
    long P90Us,
    long P95Us,
    long P99Us,
    long MaxUs,
    IReadOnlyDictionary<int, long> StatusCodes)
{
    public long Errors => HttpErrors + Timeouts + ConnectionErrors + ExtractionErrors;

    public double ErrorRatePercent => Requests == 0 ? 0 : 100.0 * Errors / Requests;

    public double AverageRequestsPerSecond => Seconds == 0 ? 0 : (double)Requests / Seconds;
}

public sealed record StepStats(int StepIndex, string Name, string Method, string Path, RunStats Stats);

/// <summary>
/// One line of the error table (FR-08 AC4). For <see cref="ErrorKind.HttpError"/>, <c>StatusCode</c> is the
/// unexpected status (0 = outside 100–599); its count is the responses with that status.
/// </summary>
public sealed record ErrorGroup(int StepIndex, string StepName, ErrorKind Kind, int? StatusCode, long Count, int FirstSecond);

/// <summary>
/// A threshold against what was measured (latency in ms, error rate in %): of the whole run, or of the step
/// <see cref="StepIndex"/>. A step that never sent a request (<see cref="NoData"/>) fails its checks: a limit nobody
/// measured was not met.
/// </summary>
public sealed record ThresholdCheck(ThresholdMetric Metric, double Limit, double Measured, bool Passed)
{
    public int? StepIndex { get; init; }

    public string? StepName { get; init; }

    public bool NoData { get; init; }
}

/// <summary>
/// Open model (ADR-051): users planned to arrive while the run lasted, and those whose first request was answered or
/// failed. The others were still waiting, for a free virtual user or for that answer.
/// </summary>
public sealed record ArrivalStats(long Planned, long Served);

public sealed record RunAnalysis(
    RunStats Overall, IReadOnlyList<StepStats> Steps, IReadOnlyList<ErrorGroup> Errors, IReadOnlyList<ThresholdCheck> Checks, CapacityResult Capacity)
{
    /// <summary>Null in the closed model.</summary>
    public ArrivalStats? Arrivals { get; init; }

    public bool HasData => Overall.Requests > 0;

    /// <summary>True also when there are no thresholds: nothing was breached.</summary>
    public bool ThresholdsMet => Checks.All(c => c.Passed);

    /// <summary>
    /// FR-08 AC2 / §11: only a run that completed as planned, on an agent that kept up, with data, gets
    /// Passed/Failed; anything else is Inconclusive.
    /// </summary>
    public RunVerdict VerdictFor(bool completed, bool agentSaturated) =>
        !completed || agentSaturated || !HasData ? RunVerdict.Inconclusive
        : ThresholdsMet ? RunVerdict.Passed
        : RunVerdict.Failed;
}

/// <summary>
/// The numbers of a run report (FR-08, §10, §11) from its stored seconds. Percentiles always come from merged
/// histograms (whole run, one step, one window), never from averaging per-second percentiles. Only step rows
/// are read; whole-scenario rows (step −1) are ignored, because they are the same data merged once more.
/// </summary>
public static class RunAnalyzer
{
    public static RunAnalysis Analyze(ScenarioDefinition scenario, IEnumerable<SecondSample> samples, int maxRequestsPerSecond)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        ArgumentNullException.ThrowIfNull(samples);
        var steps = scenario.Steps;
        var overall = new Accumulator();
        var perStep = steps.Select(_ => new Accumulator()).ToArray();
        var errors = new Dictionary<(int Step, ErrorKind Kind, int? Code), (long Count, int FirstSecond)>();
        var windows = new List<AnalysisWindow>();
        var window = new WindowAccumulator(scenario);
        var lastSecond = -1;

        var bySecond = samples.Where(s => s.StepIndex >= 0 && s.StepIndex < steps.Count).GroupBy(s => s.Second).OrderBy(g => g.Key);
        foreach (var second in bySecond)
        {
            var windowStart = second.Key / CapacityAnalyzer.WindowSeconds * CapacityAnalyzer.WindowSeconds;
            if (window.Seconds > 0 && window.Start != windowStart)
            {
                window.CloseInto(windows);
            }

            lastSecond = second.Key;
            window.Start = windowStart;
            var requests = 0;
            var virtualUsers = 0;
            foreach (var row in second)
            {
                var step = steps[row.StepIndex];
                overall.AddCounts(row);
                perStep[row.StepIndex].AddCounts(row);
                perStep[row.StepIndex].AddSecond(row.Requests, row.ActiveVirtualUsers);
                window.Add(row, step.ExpectedStatus);
                requests += row.Requests;
                virtualUsers = Math.Max(virtualUsers, row.ActiveVirtualUsers);
                foreach (var (kind, code, count) in Errors(row, step.ExpectedStatus))
                {
                    var key = (row.StepIndex, kind, code);
                    errors[key] = errors.TryGetValue(key, out var seen) ? (seen.Count + count, seen.FirstSecond) : (count, row.Second);
                }
            }

            overall.AddSecond(requests, virtualUsers);
            window.AddSecond(virtualUsers);
        }

        if (window.Seconds > 0)
        {
            window.CloseInto(windows);
        }

        var overallStats = overall.ToStats();
        return new RunAnalysis(
            overallStats,
            [.. steps.Select((s, i) => new StepStats(i, s.Name, s.Method, s.Path, perStep[i].ToStats()))
                .OrderByDescending(s => s.Stats.P95Us).ThenBy(s => s.StepIndex)],
            [.. errors.Select(e => new ErrorGroup(e.Key.Step, steps[e.Key.Step].Name, e.Key.Kind, e.Key.Code, e.Value.Count, e.Value.FirstSecond))
                .OrderByDescending(e => e.Count).ThenBy(e => e.FirstSecond).ThenBy(e => e.StepIndex)],
            [.. Checks(scenario.Thresholds, overallStats), .. steps.SelectMany((step, i) => StepChecks(step, i, perStep[i].ToStats()))],
            CapacityAnalyzer.Analyze(windows, scenario.Thresholds, maxRequestsPerSecond))
        {
            Arrivals = scenario.LoadModel == LoadModel.Open && perStep.Length > 0
                ? new ArrivalStats((long)Math.Round(LoadProfile.ArrivalsUntil(scenario.Stages, lastSecond + 1)), perStep[0].Requests)
                : null,
        };
    }

    /// <summary>"HTTP 503", "timeouts", ... as the report sentence names the dominant error.</summary>
    public static string Describe(ErrorKind kind, int? statusCode) => kind switch
    {
        ErrorKind.Timeout => "timeouts",
        ErrorKind.ConnectionError => "connection errors",
        ErrorKind.ExtractionError => "responses without an expected value",
        _ when statusCode is null or 0 => "an unusual HTTP status",
        _ => $"HTTP {statusCode}",
    };

    private static IEnumerable<(ErrorKind Kind, int? Code, int Count)> Errors(SecondSample row, int? expectedStatus)
    {
        if (row.Timeouts > 0)
        {
            yield return (ErrorKind.Timeout, null, row.Timeouts);
        }

        if (row.ConnectionErrors > 0)
        {
            yield return (ErrorKind.ConnectionError, null, row.ConnectionErrors);
        }

        if (row.ExtractionErrors > 0)
        {
            yield return (ErrorKind.ExtractionError, null, row.ExtractionErrors);
        }

        if (row.HttpErrors > 0)
        {
            foreach (var (code, count) in row.StatusCodes)
            {
                if (count > 0 && !StatusExpectation.IsExpected(expectedStatus, code))
                {
                    yield return (ErrorKind.HttpError, code, count);
                }
            }
        }
    }

    private static IEnumerable<ThresholdCheck> StepChecks(ScenarioStep step, int index, RunStats stats)
    {
        var noData = stats.Requests == 0;
        return Checks(step.Thresholds, stats)
            .Select(c => c with { Passed = c.Passed && !noData, StepIndex = index, StepName = step.Name, NoData = noData });
    }

    private static List<ThresholdCheck> Checks(ScenarioThresholds? thresholds, RunStats stats)
    {
        var checks = new List<ThresholdCheck>();
        if (thresholds?.P95LatencyMs is { } p95)
        {
            checks.Add(new ThresholdCheck(ThresholdMetric.P95LatencyMs, p95, stats.P95Us / 1000.0, stats.P95Us <= p95 * 1000));
        }

        if (thresholds?.P99LatencyMs is { } p99)
        {
            checks.Add(new ThresholdCheck(ThresholdMetric.P99LatencyMs, p99, stats.P99Us / 1000.0, stats.P99Us <= p99 * 1000));
        }

        if (thresholds?.MaxErrorRatePercent is { } errors)
        {
            checks.Add(new ThresholdCheck(ThresholdMetric.ErrorRatePercent, errors, stats.ErrorRatePercent, stats.ErrorRatePercent <= errors));
        }

        return checks;
    }

    private sealed class Accumulator
    {
        private readonly LatencyHistogram _histogram = new();
        private readonly SortedDictionary<int, long> _statusCodes = [];
        private long _requests, _successes, _httpErrors, _timeouts, _connectionErrors, _bodyTooLarge, _extractionErrors;
        private int _seconds, _maxRequestsPerSecond, _peakVirtualUsers;

        public long Requests => _requests;

        public void AddCounts(SecondSample row)
        {
            _requests += row.Requests;
            _successes += row.Successes;
            _httpErrors += row.HttpErrors;
            _timeouts += row.Timeouts;
            _connectionErrors += row.ConnectionErrors;
            _bodyTooLarge += row.BodyTooLarge;
            _extractionErrors += row.ExtractionErrors;
            foreach (var (code, count) in row.StatusCodes)
            {
                _statusCodes[code] = _statusCodes.GetValueOrDefault(code) + count;
            }

            _histogram.AddEncoded(row.Histogram.Span);
        }

        public void AddSecond(int requests, int virtualUsers)
        {
            _seconds++;
            _maxRequestsPerSecond = Math.Max(_maxRequestsPerSecond, requests);
            _peakVirtualUsers = Math.Max(_peakVirtualUsers, virtualUsers);
        }

        public RunStats ToStats() => new(
            _requests, _successes, _httpErrors, _timeouts, _connectionErrors, _bodyTooLarge, _extractionErrors, _seconds, _maxRequestsPerSecond, _peakVirtualUsers,
            _histogram.ValueAtPercentile(50), _histogram.ValueAtPercentile(90), _histogram.ValueAtPercentile(95), _histogram.ValueAtPercentile(99),
            _histogram.MaxValue, _statusCodes);
    }

    /// <summary>Collects one 10 s window; reuses its histogram for the next one.</summary>
    private sealed class WindowAccumulator(ScenarioDefinition scenario)
    {
        private readonly LatencyHistogram _histogram = new();
        private readonly Dictionary<(ErrorKind, int?), long> _errors = [];
        private long _virtualUserSeconds;
        private int _requests, _errorCount;

        public int Start { get; set; }

        public int Seconds { get; private set; }

        public void Add(SecondSample row, int? expectedStatus)
        {
            _requests += row.Requests;
            _errorCount += row.Errors;
            _histogram.AddEncoded(row.Histogram.Span);
            foreach (var (kind, code, count) in Errors(row, expectedStatus))
            {
                _errors[(kind, code)] = _errors.GetValueOrDefault((kind, code)) + count;
            }
        }

        public void AddSecond(int virtualUsers)
        {
            Seconds++;
            _virtualUserSeconds += virtualUsers;
        }

        private double PlannedArrivalsPerSecond()
        {
            var end = Math.Min(Start + CapacityAnalyzer.WindowSeconds, scenario.TotalDurationSeconds);
            return end <= Start ? 0 : (LoadProfile.ArrivalsUntil(scenario.Stages, end) - LoadProfile.ArrivalsUntil(scenario.Stages, Start)) / (end - Start);
        }

        /// <summary>Adds the window unless it is too short to judge or nothing happened in it, then starts over.</summary>
        public void CloseInto(List<AnalysisWindow> windows)
        {
            if (Seconds >= CapacityAnalyzer.MinWindowSeconds && (_virtualUserSeconds > 0 || _requests > 0))
            {
                var top = _errors.Count == 0 ? ((ErrorKind, int?)?)null : _errors.MaxBy(e => e.Value).Key;
                windows.Add(new AnalysisWindow(
                    Start, Seconds, (double)_virtualUserSeconds / Seconds, _requests, _errorCount,
                    _histogram.ValueAtPercentile(95), _histogram.ValueAtPercentile(99))
                {
                    TopError = top is { } t ? Describe(t.Item1, t.Item2) : null,
                    ArrivalsPerSecond = scenario.LoadModel == LoadModel.Open ? PlannedArrivalsPerSecond() : null,
                });
            }

            _histogram.Reset();
            _errors.Clear();
            _virtualUserSeconds = 0;
            _requests = 0;
            _errorCount = 0;
            Seconds = 0;
        }
    }
}
