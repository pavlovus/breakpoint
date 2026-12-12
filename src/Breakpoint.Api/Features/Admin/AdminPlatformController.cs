using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Breakpoint.Api.Data;
using Breakpoint.Api.Data.Entities;
using Breakpoint.Api.Features.Runs;
using Breakpoint.Api.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Breakpoint.Api.Features.Admin;

/// <summary>Kill switch (FR-12 AC4) and the audit log (§17).</summary>
[ApiController]
[Route("api/admin")]
[Authorize(Roles = Roles.Admin)]
public sealed partial class AdminPlatformController(
    AppDbContext db, KillSwitch killSwitch, TimeProvider clock, ILogger<AdminPlatformController> logger) : ControllerBase
{
    [HttpGet("kill-switch")]
    public async Task<KillSwitchResponse> GetKillSwitch(CancellationToken cancellationToken) =>
        new(await killSwitch.IsOnAsync(db, cancellationToken));

    /// <summary>
    /// On: active runs are stopped, new runs are refused, agents get no jobs and <c>continue=false</c>.
    /// </summary>
    [HttpPost("kill-switch")]
    public async Task<KillSwitchResponse> SetKillSwitch(KillSwitchRequest request, CancellationToken cancellationToken)
    {
        var adminId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        for (var attempt = 0; ; attempt++)
        {
            var now = clock.GetUtcNow();
            await killSwitch.SetAsync(db, request.Enabled, cancellationToken);
            var stopped = request.Enabled ? await StopActiveRunsAsync(now, cancellationToken) : 0;
            AuditLog.Add(db, now, adminId, "killswitch.set", nameof(PlatformSetting), Guid.Empty, new { request.Enabled, stoppedRuns = stopped });
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                killSwitch.Remember(request.Enabled);
                LogKillSwitch(adminId, request.Enabled, stopped);
                return new KillSwitchResponse(request.Enabled);
            }
            catch (DbUpdateConcurrencyException) when (attempt < 5)
            {
                // A run changed meanwhile (agent, watchdog): redo with fresh data, so no queued run survives the switch.
                db.ChangeTracker.Clear();
            }
        }
    }

    [HttpGet("audit")]
    public async Task<AuditPage> Audit(
        [FromQuery, Range(1, int.MaxValue)] int page = 1, [FromQuery, Range(1, 100)] int pageSize = 50, CancellationToken cancellationToken = default)
    {
        var total = await db.AuditEntries.CountAsync(cancellationToken);
        var items = await db.AuditEntries.AsNoTracking()
            .OrderByDescending(a => a.At).ThenByDescending(a => a.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(a => new AuditEntryResponse(a.Id, a.At, a.UserId, a.Action, a.EntityType, a.EntityId, a.Details))
            .ToListAsync(cancellationToken);
        return new AuditPage(items, page, pageSize, total);
    }

    /// <summary>Queued runs are cancelled; assigned/running ones get CancelRequested (their agents also get continue=false).</summary>
    private async Task<int> StopActiveRunsAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var active = await db.Runs.IgnoreQueryFilters([AppDbContext.OwnerFilter])
            .Where(r => RunStateMachine.ActiveStatuses.Contains(r.Status))
            .ToListAsync(cancellationToken);
        foreach (var run in active)
        {
            if (run.Status == RunStatus.Queued)
            {
                RunStateMachine.Transition(run, RunStatus.Cancelled, now);
            }
            else
            {
                run.CancelRequested = true;
            }
        }

        return active.Count;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Admin {AdminId} set the kill switch to {Enabled}; {Runs} active run(s) stopped")]
    private partial void LogKillSwitch(Guid adminId, bool enabled, int runs);
}

public sealed record KillSwitchRequest(bool Enabled);

public sealed record KillSwitchResponse(bool Enabled);

public sealed record AuditEntryResponse(Guid Id, DateTimeOffset At, Guid? UserId, string Action, string EntityType, string EntityId, string Details);

public sealed record AuditPage(IReadOnlyList<AuditEntryResponse> Items, int Page, int PageSize, int Total);
