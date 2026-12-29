using System.Security.Claims;
using System.Threading.RateLimiting;
using Breakpoint.Api.Features.Reports;
using Breakpoint.Api.Features.Runs;
using Breakpoint.Api.Infrastructure;
using Breakpoint.Contracts.Agents;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.RateLimiting;

namespace Breakpoint.Api.Features.Agents;

/// <summary>Bound from the <c>Agents</c> section.</summary>
public sealed class AgentsOptions
{
    public const string Section = "Agents";

    /// <summary>Online = last heartbeat younger than this (FR-11 AC3).</summary>
    public int HeartbeatTimeoutSeconds { get; set; } = 30;

    /// <summary>How long <c>jobs/next</c> holds the request when there is no work.</summary>
    public int LongPollSeconds { get; set; } = 20;
}

internal static class AgentsServiceCollectionExtensions
{
    public const string AgentPolicy = "agent";
    public const string AgentRateLimitPolicy = "agent";

    /// <summary>Runs, the watchdog, the agent protocol and its authentication scheme.</summary>
    public static IServiceCollection AddRunsAndAgents(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<RunOptions>(configuration.GetSection(RunOptions.Section));
        services.Configure<AgentsOptions>(configuration.GetSection(AgentsOptions.Section));
        services.AddSingleton<RunSignals>();
        services.AddSingleton<KillSwitch>();
        services.AddSingleton<AgentPresence>();
        services.AddSingleton<PlatformMetrics>();
        services.AddSingleton<AgentCredentialCache>();
        services.AddScoped<RunStarter>();
        services.AddScoped<RunCanceller>();
        services.AddScoped<RunReports>();
        services.AddSingleton<RunLiveFeed>();
        services.AddSingleton<RunStatusBroadcaster>();
        services.AddScoped<RunWatchdog>();
        services.AddScoped<HistogramRetention>();
        services.AddHostedService<RunWatchdogService>();

        // Metrics batches arrive gzip-compressed (§10). The request size limit applies to the decompressed body.
        services.AddRequestDecompression();

        services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, AgentAuthenticationHandler>(AgentAuth.Scheme, configureOptions: null);
        services.AddAuthorizationBuilder().AddPolicy(AgentPolicy, policy => policy
            .AddAuthenticationSchemes(AgentAuth.Scheme)
            .RequireAuthenticatedUser()
            .RequireClaim(AgentAuthenticationHandler.AgentIdClaim));

        services.Configure<RateLimiterOptions>(limiter =>
        {
            // Per agent: metrics 1/s + heartbeats + polls + retries stay far below this.
            limiter.AddPolicy(AgentRateLimitPolicy, context => RateLimitPartition.GetFixedWindowLimiter(
                context.User.FindFirstValue(AgentAuthenticationHandler.AgentIdClaim) ?? "anonymous",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 600, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));

            // Starting a run makes the platform send load somewhere (§17).
            limiter.AddPolicy(RunsController.StartRateLimitPolicy, context => RateLimitPartition.GetFixedWindowLimiter(
                context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "anonymous",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
        });

        return services;
    }
}
