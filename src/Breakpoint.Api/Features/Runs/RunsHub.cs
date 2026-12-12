using Breakpoint.Api.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Breakpoint.Api.Features.Runs;

/// <summary>
/// Live run view (FR-07 AC1). A client joins group <c>run:{id}</c> only for a run of its own; the server then
/// pushes <c>RunPoint</c> per stored second and <c>RunStatusChanged</c> per status change (<see cref="RunLiveFeed"/>).
/// Cookie-authenticated like the rest of the UI API; the cookie is SameSite=Strict, so a page on another site can't
/// open this socket with the user's session (cross-site WebSocket hijacking).
/// </summary>
[Authorize]
public sealed class RunsHub(AppDbContext db) : Hub
{
    public const string Path = "/hubs/runs";

    public static string Group(Guid runId) => $"run:{runId}";

    public async Task JoinRun(Guid runId)
    {
        // Hub calls don't go through the request pipeline the owner filter reads its user from, so the owner check
        // is explicit here, against the connection's authenticated user.
        var userId = Guid.TryParse(Context.UserIdentifier, out var id) ? id : Guid.Empty;
        var owned = await db.Runs.IgnoreQueryFilters([AppDbContext.OwnerFilter])
            .AnyAsync(r => r.Id == runId && r.Project.OwnerId == userId, Context.ConnectionAborted);
        if (!owned)
        {
            // Same answer as a run that doesn't exist (FR-02 AC2: no existence leak).
            throw new HubException("Run not found.");
        }

        await Groups.AddToGroupAsync(Context.ConnectionId, Group(runId), Context.ConnectionAborted);
    }

    public Task LeaveRun(Guid runId) => Groups.RemoveFromGroupAsync(Context.ConnectionId, Group(runId), Context.ConnectionAborted);
}
