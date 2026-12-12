using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Breakpoint.Api.Data;
using Breakpoint.Api.Data.Entities;
using Breakpoint.Api.Features.Agents;
using Breakpoint.Api.Infrastructure;
using Breakpoint.Contracts.Agents;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Breakpoint.Api.Features.Admin;

/// <summary>Register, rotate, disable and watch load agents (FR-11, US-7).</summary>
[ApiController]
[Route("api/admin/agents")]
[Authorize(Roles = Roles.Admin)]
public sealed class AdminAgentsController(
    AppDbContext db, AgentCredentialCache credentials, AgentPresence presence, IOptions<AgentsOptions> options, TimeProvider clock)
    : ControllerBase
{
    private Guid AdminId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    [HttpGet]
    public async Task<IReadOnlyList<AgentResponse>> List(CancellationToken cancellationToken)
    {
        var agents = await db.Agents.AsNoTracking().OrderBy(a => a.Name).ToListAsync(cancellationToken);
        var current = await db.Runs.IgnoreQueryFilters([AppDbContext.OwnerFilter]).AsNoTracking()
            .Where(r => r.AgentId != null && (r.Status == RunStatus.Assigned || r.Status == RunStatus.Running))
            .Select(r => new { AgentId = r.AgentId!.Value, r.Id })
            .ToListAsync(cancellationToken);
        return agents.ConvertAll(a => ToResponse(a, current.FirstOrDefault(r => r.AgentId == a.Id)?.Id));
    }

    /// <summary>FR-11 AC1: the secret is in this answer only, never again.</summary>
    [HttpPost]
    [ProducesResponseType<AgentCredentialsResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<AgentCredentialsResponse>> Register(RegisterAgentRequest request, CancellationToken cancellationToken)
    {
        var name = request.Name.Trim();
        if (await db.Agents.AnyAsync(a => a.Name == name, cancellationToken))
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: $"An agent named {name} already exists.");
        }

        var secret = AgentSecrets.Generate();
        var now = clock.GetUtcNow();
        var agent = new Agent
        {
            Name = name,
            Region = string.IsNullOrWhiteSpace(request.Region) ? null : request.Region.Trim(),
            SecretHash = AgentSecrets.Hash(secret),
            CreatedAt = now,
        };
        db.Agents.Add(agent);
        AuditLog.Add(db, now, AdminId, "agent.register", nameof(Agent), agent.Id, new { agent.Name, agent.Region });
        await db.SaveChangesAsync(cancellationToken);
        return Created($"/api/admin/agents/{agent.Id}", Credentials(agent, secret));
    }

    /// <summary>FR-11 AC2: the old secret stops working at once.</summary>
    [HttpPost("{id:guid}/rotate")]
    [ProducesResponseType<AgentCredentialsResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AgentCredentialsResponse>> Rotate(Guid id, CancellationToken cancellationToken)
    {
        var agent = await db.Agents.SingleOrDefaultAsync(a => a.Id == id, cancellationToken);
        if (agent is null)
        {
            return NotFound();
        }

        var secret = AgentSecrets.Generate();
        agent.SecretHash = AgentSecrets.Hash(secret);
        AuditLog.Add(db, clock.GetUtcNow(), AdminId, "agent.rotate", nameof(Agent), agent.Id, new { });
        await db.SaveChangesAsync(cancellationToken);
        credentials.Invalidate(agent.Id);
        return Credentials(agent, secret);
    }

    [HttpPost("{id:guid}/disable")]
    [ProducesResponseType<AgentResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public Task<ActionResult<AgentResponse>> Disable(Guid id, CancellationToken cancellationToken) => SetEnabledAsync(id, false, cancellationToken);

    [HttpPost("{id:guid}/enable")]
    [ProducesResponseType<AgentResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public Task<ActionResult<AgentResponse>> Enable(Guid id, CancellationToken cancellationToken) => SetEnabledAsync(id, true, cancellationToken);

    private async Task<ActionResult<AgentResponse>> SetEnabledAsync(Guid id, bool enabled, CancellationToken cancellationToken)
    {
        var agent = await db.Agents.SingleOrDefaultAsync(a => a.Id == id, cancellationToken);
        if (agent is null)
        {
            return NotFound();
        }

        agent.IsEnabled = enabled;
        AuditLog.Add(db, clock.GetUtcNow(), AdminId, enabled ? "agent.enable" : "agent.disable", nameof(Agent), agent.Id, new { });
        await db.SaveChangesAsync(cancellationToken);
        // A disabled agent gets 401 on its next call and stops its run (the watchdog then closes it).
        credentials.Invalidate(agent.Id);
        return ToResponse(agent, null);
    }

    private AgentCredentialsResponse Credentials(Agent agent, string secret) => new(
        ToResponse(agent, null),
        secret,
        // This host as the agent sees it (forwarded headers make it https behind App Service).
        $"Agent__ControlPlaneUrl={Request.Scheme}://{Request.Host}/\nAgent__Id={agent.Id}\nAgent__Secret={secret}\n",
        $"{AgentAuth.Scheme} {agent.Id}.{secret}");

    private AgentResponse ToResponse(Agent agent, Guid? currentRunId)
    {
        var heartbeat = presence.Get(agent.Id);
        var online = heartbeat is not null && clock.GetUtcNow() - heartbeat.At < TimeSpan.FromSeconds(options.Value.HeartbeatTimeoutSeconds);
        return new AgentResponse(
            agent.Id,
            agent.Name,
            agent.Region,
            agent.IsEnabled,
            online && agent.IsEnabled,
            heartbeat?.At ?? agent.LastHeartbeatAt,
            heartbeat?.Version ?? agent.Version,
            heartbeat?.CpuPercent,
            heartbeat?.MemoryMb,
            heartbeat?.OpenSockets,
            currentRunId);
    }
}

public sealed record RegisterAgentRequest([Required, MaxLength(100)] string Name, [MaxLength(50)] string? Region);

public sealed record AgentResponse(
    Guid Id,
    string Name,
    string? Region,
    bool IsEnabled,
    bool Online,
    DateTimeOffset? LastHeartbeatAt,
    string? Version,
    double? CpuPercent,
    long? MemoryMb,
    int? OpenSockets,
    Guid? CurrentRunId);

/// <summary>Shown once. <see cref="EnvFile"/> is ready to paste into <c>/etc/breakpoint-agent/agent.env</c>.</summary>
public sealed record AgentCredentialsResponse(AgentResponse Agent, string Secret, string EnvFile, string AuthorizationHeader);
