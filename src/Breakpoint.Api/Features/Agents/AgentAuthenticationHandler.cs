using System.Security.Claims;
using System.Text.Encodings.Web;
using Breakpoint.Api.Data;
using Breakpoint.Contracts.Agents;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Breakpoint.Api.Features.Agents;

/// <summary>
/// <c>Authorization: Agent &lt;agentId&gt;.&lt;secret&gt;</c> (FR-11 AC2). Only agent endpoints ask for this scheme,
/// and they accept no other: a browser cookie never authorizes agent calls, an agent key never a user call.
/// </summary>
public sealed class AgentAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory loggerFactory,
    UrlEncoder encoder,
    AppDbContext db,
    AgentCredentialCache cache)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, loggerFactory, encoder)
{
    /// <summary>The agent id claim. Deliberately not NameIdentifier, which means "user id" everywhere else.</summary>
    public const string AgentIdClaim = "agent_id";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        var prefix = AgentAuth.Scheme + " ";
        if (!header.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return AuthenticateResult.NoResult();
        }

        var credentials = header.AsSpan(prefix.Length).Trim();
        var dot = credentials.IndexOf('.');
        if (dot <= 0 || !Guid.TryParse(credentials[..dot], out var agentId))
        {
            return AuthenticateResult.Fail("Malformed agent credentials.");
        }

        var secret = credentials[(dot + 1)..].ToString();
        if (!cache.TryGet(agentId, out var hash, out var enabled))
        {
            var agent = await db.Agents.AsNoTracking().SingleOrDefaultAsync(a => a.Id == agentId, Context.RequestAborted);
            if (agent is null)
            {
                return AuthenticateResult.Fail("Unknown agent.");
            }

            cache.Set(agent);
            (hash, enabled) = (agent.SecretHash, agent.IsEnabled);
        }

        if (!AgentSecrets.Matches(secret, hash))
        {
            return AuthenticateResult.Fail("Invalid agent secret.");
        }

        if (!enabled)
        {
            return AuthenticateResult.Fail("Agent is disabled.");
        }

        var identity = new ClaimsIdentity([new Claim(AgentIdClaim, agentId.ToString())], AgentAuth.Scheme);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), AgentAuth.Scheme));
    }
}
