using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Breakpoint.Api.Data;
using Breakpoint.Api.Data.Entities;
using Breakpoint.Api.Infrastructure;
using Breakpoint.Contracts;
using Breakpoint.Contracts.Scenarios;
using Breakpoint.Engine.Scenarios;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Breakpoint.Api.Features.Scenarios;

[ApiController]
public sealed class ScenariosController(
    AppDbContext db, ScenarioSecrets secrets, IOptions<SafetyLimits> limits, IOptions<Quotas> quotas, TimeProvider clock) : ControllerBase
{
    /// <summary>§17: a scenario body is small; anything bigger is refused before model binding reads it.</summary>
    public const int MaxRequestBytes = 64 * 1024;

    /// <summary>The one serializer setting for definitions, so stored JSON and run snapshots look identical.</summary>
    public static readonly JsonSerializerOptions DefinitionJson = new(JsonSerializerDefaults.Web);

    [HttpGet("api/projects/{projectId:guid}/scenarios")]
    [ProducesResponseType<IReadOnlyList<ScenarioSummary>>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyList<ScenarioSummary>>> List(Guid projectId, CancellationToken cancellationToken)
    {
        if (!await db.Projects.AnyAsync(p => p.Id == projectId, cancellationToken))
        {
            return NotFound();
        }

        return await db.Scenarios
            .Where(s => s.ProjectId == projectId)
            .OrderByDescending(s => s.UpdatedAt)
            .Select(s => new ScenarioSummary(s.Id, s.Name, s.TargetId, s.Target.Origin, s.Version, s.UpdatedAt))
            .ToListAsync(cancellationToken);
    }

    [HttpPost("api/projects/{projectId:guid}/scenarios")]
    [RequestSizeLimit(MaxRequestBytes)]
    [ProducesResponseType<ScenarioResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ScenarioResponse>> Create(Guid projectId, ScenarioRequest request, CancellationToken cancellationToken)
    {
        if (!await db.Projects.AnyAsync(p => p.Id == projectId, cancellationToken))
        {
            return NotFound();
        }

        var definition = secrets.Resolve(request.Definition, storedJson: null, AddDefinitionError);
        if (await ValidateAsync(projectId, request.TargetId, definition, cancellationToken) is { } invalid)
        {
            return invalid;
        }

        if (await db.Scenarios.CountAsync(s => s.ProjectId == projectId, cancellationToken) >= quotas.Value.MaxScenariosPerProject)
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: $"A project can have at most {quotas.Value.MaxScenariosPerProject} scenarios. Delete one first.");
        }

        var now = clock.GetUtcNow();
        var scenario = new Scenario
        {
            ProjectId = projectId,
            TargetId = request.TargetId,
            Name = request.Name.Trim(),
            Definition = secrets.Serialize(definition!),
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.Scenarios.Add(scenario);
        await db.SaveChangesAsync(cancellationToken);
        return CreatedAtAction(nameof(Get), new { id = scenario.Id }, ToResponse(scenario));
    }

    [HttpGet("api/scenarios/{id:guid}")]
    [ProducesResponseType<ScenarioResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ScenarioResponse>> Get(Guid id, CancellationToken cancellationToken)
    {
        var scenario = await db.Scenarios.AsNoTracking().SingleOrDefaultAsync(s => s.Id == id, cancellationToken);
        return scenario is null ? NotFound() : ToResponse(scenario);
    }

    /// <summary>
    /// Full replace. <c>version</c> must match the stored one (409 otherwise), so a stale editor tab can't
    /// overwrite newer changes; rowversion covers the race between this check and the write.
    /// </summary>
    [HttpPut("api/scenarios/{id:guid}")]
    [RequestSizeLimit(MaxRequestBytes)]
    [ProducesResponseType<ScenarioResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ScenarioResponse>> Update(Guid id, ScenarioRequest request, CancellationToken cancellationToken)
    {
        var scenario = await db.Scenarios.SingleOrDefaultAsync(s => s.Id == id, cancellationToken);
        if (scenario is null)
        {
            return NotFound();
        }

        if (request.Version != scenario.Version)
        {
            return VersionConflict();
        }

        // A secret belongs to the host it was entered for: with another target nothing stored may be kept (ADR-046).
        var definition = secrets.Resolve(
            request.Definition, request.TargetId == scenario.TargetId ? scenario.Definition : null, AddDefinitionError);
        if (await ValidateAsync(scenario.ProjectId, request.TargetId, definition, cancellationToken) is { } invalid)
        {
            return invalid;
        }

        scenario.Name = request.Name.Trim();
        scenario.TargetId = request.TargetId;
        scenario.Definition = secrets.Serialize(definition!);
        scenario.Version++;
        scenario.UpdatedAt = clock.GetUtcNow();
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return VersionConflict();
        }

        return ToResponse(scenario);
    }

    [HttpDelete("api/scenarios/{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        // Ownership first (through the filter); the runs are then detached, not deleted: they keep their
        // name, origin and snapshot (Run.ScenarioId is NO ACTION, §7.1).
        if (!await db.Scenarios.AnyAsync(s => s.Id == id, cancellationToken))
        {
            return NotFound();
        }

        var strategy = db.Database.CreateExecutionStrategy();
        var deleted = await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            // A baseline means "of this scenario": without the scenario it is just a run.
            await db.Runs.Where(r => r.ScenarioId == id).ExecuteUpdateAsync(
                r => r.SetProperty(x => x.ScenarioId, (Guid?)null).SetProperty(x => x.IsBaseline, false), cancellationToken);
            var count = await db.Scenarios.Where(s => s.Id == id).ExecuteDeleteAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return count;
        });
        return deleted == 0 ? NotFound() : NoContent();
    }

    private void AddDefinitionError(string key, string message) =>
        ModelState.AddModelError(key.Length == 0 ? "definition" : $"definition.{key}", message);

    private async Task<ActionResult?> ValidateAsync(
        Guid projectId, Guid targetId, ScenarioDefinition? definition, CancellationToken cancellationToken)
    {
        foreach (var (key, messages) in ScenarioValidator.Validate(definition, limits.Value))
        {
            foreach (var message in messages)
            {
                AddDefinitionError(key, message);
            }
        }

        // The target must be in the same project (and therefore, through the filter, owned by the caller).
        if (!await db.Targets.AnyAsync(t => t.Id == targetId && t.ProjectId == projectId, cancellationToken))
        {
            ModelState.AddModelError("targetId", "Choose a target of this project.");
        }

        return ModelState.IsValid ? null : ValidationProblem(ModelState);
    }

    private ObjectResult VersionConflict() => Problem(
        statusCode: StatusCodes.Status409Conflict,
        title: "The scenario was changed elsewhere. Reload it and apply your edits again.");

    private static ScenarioResponse ToResponse(Scenario scenario)
    {
        var definition = ScenarioSecrets.ReadMasked(scenario.Definition);
        return new ScenarioResponse(
            scenario.Id,
            scenario.ProjectId,
            scenario.TargetId,
            scenario.Name,
            scenario.Version,
            scenario.CreatedAt,
            scenario.UpdatedAt,
            definition.TotalDurationSeconds,
            definition.PeakVirtualUsers,
            definition.PeakArrivalsPerSecond,
            definition);
    }
}

public sealed record ScenarioRequest(
    [Required, MaxLength(100)] string Name,
    Guid TargetId,
    [Required] ScenarioDefinition? Definition,
    int Version = 0);

public sealed record ScenarioSummary(Guid Id, string Name, Guid TargetId, string TargetOrigin, int Version, DateTimeOffset UpdatedAt);

public sealed record ScenarioResponse(
    Guid Id,
    Guid ProjectId,
    Guid TargetId,
    string Name,
    int Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    int TotalDurationSeconds,
    int PeakVirtualUsers,
    int? PeakArrivalsPerSecond,
    ScenarioDefinition Definition);
