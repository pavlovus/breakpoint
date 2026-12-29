using System.Security.Claims;
using System.Text.Encodings.Web;
using Breakpoint.Api.Data;
using Breakpoint.Api.Data.Entities;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Breakpoint.Api.Features.Ci;

/// <summary>
/// <c>Authorization: Bearer bp_...</c> (FR-10, ADR-037). Only <c>/api/ci/*</c> asks for this scheme and accepts no
/// other: a browser cookie never authorizes a CI call, a CI token never a UI call. The principal is the project's
/// owner (so the owner filter and the daily quota apply as they are) plus the token's project, which every CI
/// endpoint checks on top.
/// </summary>
public sealed class CiTokenAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory loggerFactory,
    UrlEncoder encoder,
    AppDbContext db,
    TimeProvider clock)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, loggerFactory, encoder)
{
    public const string SchemeName = "CiToken";
    public const string ProjectClaim = "ci_project";
    public const string TokenClaim = "ci_token";

    /// <summary>Granularity of <c>LastUsedAt</c>: a polling script must not turn every call into a write.</summary>
    public static readonly TimeSpan LastUsedResolution = TimeSpan.FromMinutes(1);

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        const string prefix = "Bearer ";
        if (!header.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return AuthenticateResult.NoResult();
        }

        var value = header[prefix.Length..].Trim();
        if (!CiTokenSecrets.TryGetPrefix(value, out var tokenPrefix))
        {
            return AuthenticateResult.Fail("Malformed CI token.");
        }

        // No caller yet, so no owner to filter by: the token itself decides whose data this is.
        var token = await db.CiTokens.IgnoreQueryFilters([AppDbContext.OwnerFilter]).AsNoTracking()
            .Where(t => t.Prefix == tokenPrefix)
            .Select(t => new { t.Id, t.ProjectId, t.SecretHash, t.RevokedAt, t.LastUsedAt, t.Project.OwnerId, OwnerDisabled = db.Users.Any(u => u.Id == t.Project.OwnerId && u.LockoutEnd == AppUser.DisabledUntil) })
            .SingleOrDefaultAsync(Context.RequestAborted);
        if (token is null || !CiTokenSecrets.Matches(value, token.SecretHash))
        {
            return AuthenticateResult.Fail("Invalid CI token.");
        }

        if (token.RevokedAt is not null)
        {
            return AuthenticateResult.Fail("CI token revoked.");
        }

        if (token.OwnerDisabled)
        {
            return AuthenticateResult.Fail("The owner of this CI token is disabled.");
        }

        var now = clock.GetUtcNow();
        if (token.LastUsedAt is null || now - token.LastUsedAt >= LastUsedResolution)
        {
            await db.CiTokens.IgnoreQueryFilters([AppDbContext.OwnerFilter])
                .Where(t => t.Id == token.Id)
                .ExecuteUpdateAsync(t => t.SetProperty(x => x.LastUsedAt, now), Context.RequestAborted);
        }

        var identity = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, token.OwnerId.ToString()),
                new Claim(ProjectClaim, token.ProjectId.ToString()),
                new Claim(TokenClaim, token.Id.ToString()),
            ],
            SchemeName);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.Headers.WWWAuthenticate = "Bearer";
        return base.HandleChallengeAsync(properties);
    }
}
