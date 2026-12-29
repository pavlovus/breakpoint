using System.Text.Json;
using System.Text.Json.Serialization;
using Breakpoint.Api.Data;
using Breakpoint.Api.Data.Entities;
using Breakpoint.Api.Features.Runs;
using Breakpoint.Api.Features.Scenarios;
using Breakpoint.Api.Infrastructure;
using Breakpoint.Contracts;
using Breakpoint.Contracts.Scenarios;
using Breakpoint.Engine.Analysis;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Breakpoint.Api.Features.Reports;

/// <summary>
/// Run reports (FR-08) on top of <see cref="RunAnalyzer"/>. The stored <see cref="RunSummary"/> is a cache of the
/// run's seconds (ADR-035): written when the agent reports the end, built on first read for runs that ended any
/// other way, and dropped when late metrics arrive. The caller has already authorized access to the run.
/// </summary>
public sealed class RunReports(AppDbContext db, IOptions<SafetyLimits> limits, TimeProvider clock)
{
    /// <summary>Bump when <see cref="RunReportContent"/> changes what older runs would show: their summaries are then
    /// recomputed on read, except those of purged runs, which must stay readable. A new member whose missing value (0,
    /// null) is right for older runs needs no bump.</summary>
    public const int FormatVersion = 1;

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    /// <summary>
    /// Analyzes the run's seconds and stages its summary (insert or replace) on the context; the caller saves.
    /// Returns the verdict a completed run earns from it.
    /// </summary>
    public async Task<(RunReportContent Content, RunVerdict Verdict)> StageSummaryAsync(Run run, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);
        using var activity = PlatformActivities.Source.StartActivity("summary.compute");
        activity?.SetTag("run.id", run.Id.ToString());
        var (content, analysis) = await ComputeAsync(run, cancellationToken);
        var json = JsonSerializer.Serialize(content, Json);
        var now = clock.GetUtcNow();
        var existing = await db.RunSummaries.IgnoreQueryFilters([AppDbContext.OwnerFilter]).SingleOrDefaultAsync(s => s.RunId == run.Id, cancellationToken);
        if (existing is null)
        {
            db.RunSummaries.Add(new RunSummary { RunId = run.Id, FormatVersion = FormatVersion, ComputedAt = now, Summary = json });
        }
        else
        {
            existing.FormatVersion = FormatVersion;
            existing.ComputedAt = now;
            existing.Summary = json;
        }

        return (content, analysis.VerdictFor(run.Status == RunStatus.Completed, run.AgentSaturated));
    }

    /// <summary>The report of an ended run: the stored summary, or a fresh one that is stored for next time.</summary>
    public async Task<RunReport> GetAsync(Run run, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);
        var stored = await db.RunSummaries.IgnoreQueryFilters([AppDbContext.OwnerFilter]).AsNoTracking()
            .SingleOrDefaultAsync(s => s.RunId == run.Id, cancellationToken);
        // A purged run has nothing left to compute from: its summary stays valid whatever its version (ADR-047).
        if (stored is not null && (stored.FormatVersion == FormatVersion || run.HistogramsPurgedAt is not null))
        {
            return ToReport(run, stored.ComputedAt, Read(stored.Summary));
        }

        var (content, verdict) = await StageSummaryAsync(run, cancellationToken);
        if (run.Status == RunStatus.Completed && run.Verdict is null)
        {
            // A run that completed before verdicts existed (migration AddRunSummaries) gets one now.
            run.Verdict = verdict;
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Another request stored the same summary first (or the run changed meanwhile): it is only a cache,
            // and the content computed here is just as valid.
            db.ChangeTracker.Clear();
        }

        return ToReport(run, clock.GetUtcNow(), content);
    }

    internal static RunReportContent Read(string summary) => JsonSerializer.Deserialize<RunReportContent>(summary, Json)!;

    private static RunReport ToReport(Run run, DateTimeOffset computedAt, RunReportContent content) =>
        new(run.Id, run.Status, run.Verdict, run.AgentSaturated, computedAt, content);

    private async Task<(RunReportContent, RunAnalysis)> ComputeAsync(Run run, CancellationToken cancellationToken)
    {
        var definition = JsonSerializer.Deserialize<ScenarioDefinition>(run.ScenarioSnapshot, ScenariosController.DefinitionJson)!;
        var rows = await db.RunSeconds.IgnoreQueryFilters([AppDbContext.OwnerFilter]).AsNoTracking()
            .Where(s => s.RunId == run.Id && s.StepIndex >= 0)
            .Select(s => new
            {
                s.Second,
                s.StepIndex,
                s.ActiveVirtualUsers,
                s.Requests,
                s.Successes,
                s.HttpErrors,
                s.Timeouts,
                s.ConnectionErrors,
                s.BodyTooLarge,
                s.ExtractionErrors,
                s.StatusCodes,
                s.Histogram,
            })
            .ToListAsync(cancellationToken);

        var samples = rows.Select(r => new SecondSample
        {
            Second = r.Second,
            StepIndex = r.StepIndex,
            ActiveVirtualUsers = r.ActiveVirtualUsers,
            Requests = r.Requests,
            Successes = r.Successes,
            HttpErrors = r.HttpErrors,
            Timeouts = r.Timeouts,
            ConnectionErrors = r.ConnectionErrors,
            BodyTooLarge = r.BodyTooLarge,
            ExtractionErrors = r.ExtractionErrors,
            StatusCodes = JsonSerializer.Deserialize<Dictionary<int, int>>(r.StatusCodes)!,
            Histogram = r.Histogram,
        });

        var analysis = RunAnalyzer.Analyze(definition, samples, limits.Value.MaxRequestsPerSecond);
        var targetName = Uri.TryCreate(run.TargetOrigin, UriKind.Absolute, out var origin) ? origin.Authority : run.TargetOrigin;
        return (RunReportContent.From(analysis, ReportSentence.Build(analysis, targetName, definition.Thresholds), analysis.Checks.Count > 0), analysis);
    }
}

/// <summary><c>GET /api/runs/{id}/report</c>. Verdict and status come from the run, the rest from its summary.</summary>
public sealed record RunReport(
    Guid RunId, RunStatus Status, RunVerdict? Verdict, bool AgentSaturated, DateTimeOffset ComputedAt, RunReportContent Summary);

/// <summary>What <see cref="RunSummary.Summary"/> holds. Latencies in ms with 1 decimal (§8.1).</summary>
public sealed record RunReportContent(
    string Sentence,
    bool HasThresholds,
    ReportStats Overall,
    IReadOnlyList<ReportStep> Steps,
    IReadOnlyList<ReportError> Errors,
    IReadOnlyList<ReportCheck> Checks,
    IReadOnlyList<ReportWindow> Windows,
    ReportWindow? CapacityPoint,
    ReportWindow? FirstBreach,
    ReportSaturation? Saturation,
    LoadModel LoadModel = LoadModel.Closed,
    ReportArrivals? Arrivals = null)
{
    public static RunReportContent From(RunAnalysis analysis, string sentence, bool hasThresholds)
    {
        ArgumentNullException.ThrowIfNull(analysis);
        var capacity = analysis.Capacity;
        return new RunReportContent(
            sentence,
            hasThresholds,
            ReportStats.From(analysis.Overall),
            [.. analysis.Steps.Select(s => new ReportStep(s.StepIndex, s.Name, s.Method, s.Path, ReportStats.From(s.Stats)))],
            [.. analysis.Errors.Select(e => new ReportError(e.StepIndex, e.StepName, e.Kind, e.StatusCode, e.Count, e.FirstSecond, RunAnalyzer.Describe(e.Kind, e.StatusCode)))],
            [.. analysis.Checks.Select(c => new ReportCheck(c.Metric, c.Limit, Math.Round(c.Measured, c.Metric == ThresholdMetric.ErrorRatePercent ? 2 : 1), c.Passed, c.StepIndex, c.StepName, c.NoData))],
            [.. capacity.Windows.Select(ReportWindow.From)],
            capacity.CapacityPoint is { } point ? ReportWindow.From(point) : null,
            capacity.FirstBreach is { } breach ? ReportWindow.From(breach) : null,
            capacity.Saturation is { } s
                ? new ReportSaturation(Math.Round(s.PlateauRequestsPerSecond, 1), Math.Round(s.FromLoad, 1), Math.Round(s.ToLoad, 1), s.FromSecond, s.AtRateCap, s.RateCap)
                : null,
            analysis.Arrivals is null ? LoadModel.Closed : LoadModel.Open,
            analysis.Arrivals is { } a ? new ReportArrivals(a.Planned, a.Served) : null);
    }
}

public sealed record ReportStats(
    long Requests,
    long Successes,
    long HttpErrors,
    long Timeouts,
    long ConnectionErrors,
    long BodyTooLarge,
    long ExtractionErrors,
    long Errors,
    double ErrorRatePercent,
    int Seconds,
    double AverageRequestsPerSecond,
    int MaxRequestsPerSecond,
    int PeakVirtualUsers,
    double P50Ms,
    double P90Ms,
    double P95Ms,
    double P99Ms,
    double MaxMs,
    IReadOnlyDictionary<int, long> StatusCodes)
{
    public static ReportStats From(RunStats s)
    {
        ArgumentNullException.ThrowIfNull(s);
        return new ReportStats(
            s.Requests, s.Successes, s.HttpErrors, s.Timeouts, s.ConnectionErrors, s.BodyTooLarge, s.ExtractionErrors, s.Errors, Math.Round(s.ErrorRatePercent, 2),
            s.Seconds, Math.Round(s.AverageRequestsPerSecond, 1), s.MaxRequestsPerSecond, s.PeakVirtualUsers,
            RunsController.Milliseconds(s.P50Us), RunsController.Milliseconds(s.P90Us), RunsController.Milliseconds(s.P95Us),
            RunsController.Milliseconds(s.P99Us), RunsController.Milliseconds(s.MaxUs), s.StatusCodes);
    }
}

public sealed record ReportStep(int StepIndex, string Name, string Method, string Path, ReportStats Stats);

public sealed record ReportError(int StepIndex, string StepName, ErrorKind Kind, int? StatusCode, long Count, int FirstSecond, string Description);

/// <summary>Without a step the check is about the whole run (as in every summary stored before step limits existed).</summary>
public sealed record ReportCheck(
    ThresholdMetric Metric, double Limit, double Measured, bool Passed, int? StepIndex = null, string? StepName = null, bool NoData = false);

public sealed record ReportWindow(
    int StartSecond, int Seconds, double AverageVirtualUsers, double RequestsPerSecond, double ErrorRatePercent, double P95Ms, double P99Ms,
    string? TopError, bool? MeetsThresholds, double? ArrivalsPerSecond = null)
{
    public static ReportWindow From(AnalysisWindow w)
    {
        ArgumentNullException.ThrowIfNull(w);
        return new ReportWindow(
            w.StartSecond, w.Seconds, Math.Round(w.AverageVirtualUsers, 1), Math.Round(w.RequestsPerSecond, 1), Math.Round(w.ErrorRatePercent, 2),
            RunsController.Milliseconds(w.P95Us), RunsController.Milliseconds(w.P99Us), w.TopError, w.MeetsThresholds,
            w.ArrivalsPerSecond is { } arrivals ? Math.Round(arrivals, 1) : null);
    }
}

/// <summary>Open model: planned users and those served (<see cref="ArrivalStats"/>).</summary>
public sealed record ReportArrivals(long Planned, long Served);

/// <summary>In the open model "virtual users" here are new users per second; the names stay, stored summaries use them.</summary>
public sealed record ReportSaturation(
    double PlateauRequestsPerSecond, double FromVirtualUsers, double ToVirtualUsers, int FromSecond, bool AtRateCap, int RateCap);
