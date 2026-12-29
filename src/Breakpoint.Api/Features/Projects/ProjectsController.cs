using System.ComponentModel.DataAnnotations;
using Breakpoint.Api.Data;
using Breakpoint.Api.Data.Entities;
using Breakpoint.Api.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Breakpoint.Api.Features.Projects;

/// <summary>
/// The owner query filter does the isolation (FR-02): every lookup below is implicitly
/// "... AND OwnerId = @currentUser", so another user's project id behaves exactly like a missing one.
/// </summary>
[ApiController]
[Route("api/projects")]
public sealed class ProjectsController(AppDbContext db, ICurrentUser currentUser, IOptions<Quotas> quotas, TimeProvider clock) : ControllerBase
{
    [HttpGet]
    public async Task<IReadOnlyList<ProjectResponse>> List(CancellationToken cancellationToken) =>
        await db.Projects
            .OrderByDescending(p => p.CreatedAt)
            .Take(100)
            .Select(p => new ProjectResponse(p.Id, p.Name, p.CreatedAt))
            .ToListAsync(cancellationToken);

    [HttpGet("{id:guid}")]
    [ProducesResponseType<ProjectResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ProjectResponse>> Get(Guid id, CancellationToken cancellationToken)
    {
        var project = await db.Projects
            .Where(p => p.Id == id)
            .Select(p => new ProjectResponse(p.Id, p.Name, p.CreatedAt))
            .SingleOrDefaultAsync(cancellationToken);
        return project is null ? NotFound() : project;
    }

    [HttpPost]
    [ProducesResponseType<ProjectResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ProjectResponse>> Create(ProjectRequest request, CancellationToken cancellationToken)
    {
        if (await db.Projects.CountAsync(cancellationToken) >= quotas.Value.MaxProjectsPerUser)
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: $"You can have at most {quotas.Value.MaxProjectsPerUser} projects. Delete one first.");
        }

        var project = new Project
        {
            // The owner comes from the session, never from the request body (no mass assignment).
            OwnerId = currentUser.Id ?? throw new InvalidOperationException("Authenticated request without a user id."),
            Name = request.Name.Trim(),
            CreatedAt = clock.GetUtcNow(),
        };
        db.Projects.Add(project);
        await db.SaveChangesAsync(cancellationToken);
        return CreatedAtAction(nameof(Get), new { id = project.Id }, ToResponse(project));
    }

    [HttpPut("{id:guid}")]
    [ProducesResponseType<ProjectResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ProjectResponse>> Rename(Guid id, ProjectRequest request, CancellationToken cancellationToken)
    {
        var project = await db.Projects.SingleOrDefaultAsync(p => p.Id == id, cancellationToken);
        if (project is null)
        {
            return NotFound();
        }

        project.Name = request.Name.Trim();
        await db.SaveChangesAsync(cancellationToken);
        return ToResponse(project);
    }

    [HttpDelete("{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        // ExecuteDelete runs through the same query filter: another user's project deletes 0 rows.
        var deleted = await db.Projects.Where(p => p.Id == id).ExecuteDeleteAsync(cancellationToken);
        return deleted == 0 ? NotFound() : NoContent();
    }

    private static ProjectResponse ToResponse(Project project) => new(project.Id, project.Name, project.CreatedAt);
}

public sealed record ProjectRequest([Required, MinLength(1), MaxLength(100)] string Name);

public sealed record ProjectResponse(Guid Id, string Name, DateTimeOffset CreatedAt);
