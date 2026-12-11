using Breakpoint.Api.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Breakpoint.Api.Features.Admin;

/// <summary>
/// FR-02 AC3: an Admin can read every project for audit purposes. Read-only on purpose; admin
/// changes to someone else's data would need their own audited endpoints.
/// </summary>
[ApiController]
[Route("api/admin/projects")]
[Authorize(Roles = Roles.Admin)]
public sealed class AdminProjectsController(AppDbContext db) : ControllerBase
{
    [HttpGet]
    public async Task<IReadOnlyList<AdminProjectResponse>> List(CancellationToken cancellationToken) =>
        await db.Projects
            // The only place the owner filter is switched off, and only for an Admin.
            .IgnoreQueryFilters([AppDbContext.OwnerFilter])
            .OrderByDescending(p => p.CreatedAt)
            .Take(500)
            .Join(db.Users, p => p.OwnerId, u => u.Id, (p, u) => new AdminProjectResponse(p.Id, p.Name, p.CreatedAt, u.Id, u.Email ?? string.Empty))
            .ToListAsync(cancellationToken);
}

public sealed record AdminProjectResponse(Guid Id, string Name, DateTimeOffset CreatedAt, Guid OwnerId, string OwnerEmail);
