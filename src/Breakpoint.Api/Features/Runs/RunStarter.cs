using Breakpoint.Api.Data;
using Breakpoint.Api.Data.Entities;
using Breakpoint.Api.Features.Scenarios;
using Breakpoint.Api.Features.Targets;
using Breakpoint.Api.Infrastructure;
using Breakpoint.Contracts;
using Breakpoint.Engine.Scenarios;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Breakpoint.Api.Features.Runs;

/// <summary>
/// Every check before load may be sent (FR-05 AC2), in one place for the UI and the CI API: the
/// scenario is the caller's (and in the caller's project, for a CI token), the kill switch is off, the scenario is still valid under today's caps, the
/// target is verified and <b>still serves its token right now</b> (FR-03 AC4), the daily quota is not used up.
/// </summary>
public sealed partial class RunStarter(
    AppDbContext db,
    TargetVerifier verifier,
    KillSwitch killSwitch,
    ScenarioSecrets secrets,
    RunSignals signals,
    IOptions<SafetyLimits> limits,
    TimeProvider clock,
    ILogger<RunStarter> logger)
{
    private const string StartAction = "run.start";

    public async Task<RunStartResult> StartAsync(Guid scenarioId, RunCaller caller, string? label, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(caller);
        using var activity = PlatformActivities.Source.StartActivity("run.start");
        var result = await CheckAndQueueAsync(scenarioId, caller, label, cancellationToken);
        activity?.SetTag("run.id", result.Run?.Id.ToString());
        activity?.SetTag("run.start.status", result.StatusCode);
        return result;
    }

    private async Task<RunStartResult> CheckAndQueueAsync(Guid scenarioId, RunCaller caller, string? label, CancellationToken cancellationToken)
    {
        var userId = caller.UserId;

        // Through the owner filter: another user's scenario is simply not found. A CI token is narrowed to its
        // project: the owner's scenarios elsewhere are just as invisible to it.
        var scenario = await db.Scenarios.Include(s => s.Target).SingleOrDefaultAsync(s => s.Id == scenarioId, cancellationToken);
        if (scenario is null || (caller.ProjectId is { } projectId && scenario.ProjectId != projectId))
        {
            return RunStartResult.Problem(StatusCodes.Status404NotFound, "Scenario not found.");
        }

        // A session outlives the account's end by up to a minute; load must not.
        if (await db.Users.AnyAsync(u => u.Id == userId && u.LockoutEnd == AppUser.DisabledUntil, cancellationToken))
        {
            return RunStartResult.Problem(StatusCodes.Status403Forbidden, "This account was disabled by an administrator.");
        }

        if (await killSwitch.IsOnAsync(db, cancellationToken))
        {
            return RunStartResult.Problem(StatusCodes.Status409Conflict, "Load testing is paused by an administrator (kill switch).");
        }

        if (!secrets.TryReveal(scenario.Definition, out var definition))
        {
            return RunStartResult.Problem(
                StatusCodes.Status409Conflict, "A secret header of this scenario can no longer be decrypted. Enter its value again and save.");
        }

        var errors = ScenarioValidator.Validate(definition, limits.Value);
        if (errors.Count > 0)
        {
            return RunStartResult.Invalid(errors.ToDictionary(e => e.Key.Length == 0 ? "definition" : $"definition.{e.Key}", e => e.Value));
        }

        var now = clock.GetUtcNow();
        var target = scenario.Target;
        if (target.VerifiedAt is null || target.VerificationExpiresAt <= now)
        {
            return RunStartResult.Problem(
                StatusCodes.Status409Conflict, $"{target.Origin} is not verified (or its verification expired). Verify the target first.");
        }

        var since = now.AddDays(-1);
        // From the audit log, not from the runs: those go away with their project, and deleting it would reset the quota.
        var startedToday = await db.AuditEntries.CountAsync(a => a.UserId == userId && a.Action == StartAction && a.At > since, cancellationToken);
        if (startedToday >= limits.Value.MaxRunsPerUserPerDay)
        {
            return RunStartResult.Problem(
                StatusCodes.Status429TooManyRequests, $"Daily limit reached: at most {limits.Value.MaxRunsPerUserPerDay} runs in 24 hours.");
        }

        // Ownership can change at any time: fetch the file again right before sending load.
        var recheck = await verifier.VerifyAsync(target.Origin, target.VerificationToken, target.VerificationMethod, cancellationToken);
        target.LastVerificationAttemptAt = now;
        target.LastVerificationError = recheck.Error;
        if (!recheck.Success)
        {
            // Same rule as "Verify now": a failed check withdraws the verification.
            target.VerifiedAt = null;
            target.VerificationExpiresAt = null;
            await db.SaveChangesAsync(cancellationToken);
            return RunStartResult.Problem(StatusCodes.Status409Conflict, $"Ownership re-check failed: {recheck.Error}");
        }

        var run = new Run
        {
            ProjectId = scenario.ProjectId,
            ScenarioId = scenario.Id,
            ScenarioName = scenario.Name,
            TargetOrigin = target.Origin,
            ScenarioSnapshot = scenario.Definition,
            Trigger = caller.Trigger,
            Label = string.IsNullOrWhiteSpace(label) ? null : label.Trim(),
            StartedByUserId = userId,
            QueuedAt = now,
            PlannedDurationSeconds = definition.TotalDurationSeconds,
            PeakVirtualUsers = definition.PeakVirtualUsers,
            PeakArrivalsPerSecond = definition.PeakArrivalsPerSecond,
        };
        db.Runs.Add(run);
        AuditLog.Add(db, now, userId, StartAction, nameof(Run), run.Id, new
        {
            scenarioId = scenario.Id,
            targetOrigin = target.Origin,
            peakVirtualUsers = run.PeakVirtualUsers,
            peakArrivalsPerSecond = run.PeakArrivalsPerSecond,
            durationSeconds = run.PlannedDurationSeconds,
            trigger = caller.Trigger,
            run.Label,
            ciTokenId = caller.CiTokenId,
        });
        await db.SaveChangesAsync(cancellationToken);

        signals.RunQueued();
        LogRunQueued(run.Id, userId, run.PeakVirtualUsers, run.PeakArrivalsPerSecond, run.PlannedDurationSeconds);
        return RunStartResult.Started(run);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Run {RunId} queued by {UserId}: {VirtualUsers} VUs, {ArrivalsPerSecond} new users/s, {DurationSeconds} s")]
    private partial void LogRunQueued(Guid runId, Guid userId, int virtualUsers, int? arrivalsPerSecond, int durationSeconds);
}

/// <summary>Who starts or cancels a run: a user in the UI, or a CI token acting for the project's owner (ADR-037).</summary>
public sealed record RunCaller(Guid UserId, RunTrigger Trigger, Guid? ProjectId = null, Guid? CiTokenId = null);

public sealed record RunStartResult(Run? Run, int StatusCode, string? Title, IDictionary<string, string[]>? Errors)
{
    public static RunStartResult Started(Run run) => new(run, StatusCodes.Status201Created, null, null);

    public static RunStartResult Problem(int statusCode, string title) => new(null, statusCode, title, null);

    public static RunStartResult Invalid(IDictionary<string, string[]> errors) => new(null, StatusCodes.Status400BadRequest, null, errors);
}
