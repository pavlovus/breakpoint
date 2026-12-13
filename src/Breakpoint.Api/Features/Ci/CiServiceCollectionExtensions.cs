using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.RateLimiting;

namespace Breakpoint.Api.Features.Ci;

internal static class CiServiceCollectionExtensions
{
    public const string CiPolicy = "ci";
    public const string CiRateLimitPolicy = "ci";

    /// <summary>The CI token scheme, its policy and a rate limit per token (§17).</summary>
    public static IServiceCollection AddCi(this IServiceCollection services)
    {
        services.AddAuthentication()
            .AddScheme<AuthenticationSchemeOptions, CiTokenAuthenticationHandler>(CiTokenAuthenticationHandler.SchemeName, configureOptions: null);
        services.AddAuthorizationBuilder().AddPolicy(CiPolicy, policy => policy
            .AddAuthenticationSchemes(CiTokenAuthenticationHandler.SchemeName)
            .RequireAuthenticatedUser()
            .RequireClaim(CiTokenAuthenticationHandler.ProjectClaim));

        services.Configure<RateLimiterOptions>(limiter =>
            // perf-gate.sh polls every 5 s (12/min); this leaves room for retries and parallel pipelines.
            limiter.AddPolicy(CiRateLimitPolicy, context => RateLimitPartition.GetFixedWindowLimiter(
                context.User.FindFirst(CiTokenAuthenticationHandler.TokenClaim)?.Value ?? "anonymous",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 60, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 })));

        return services;
    }
}
