using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace Breakpoint.Api.Features.Sharing;

internal static class SharingServiceCollectionExtensions
{
    public const string SharedRateLimitPolicy = "shared";

    /// <summary>The public shared-report endpoint is limited per client IP (§17): it is the only anonymous data read.</summary>
    public static IServiceCollection AddSharing(this IServiceCollection services)
    {
        services.Configure<RateLimiterOptions>(limiter =>
            // A viewer of a live run asks 12 times a minute, and an office shares one address: room for ten of them.
            // The limit protects the database, not the tokens (their space is 2^256).
            limiter.AddPolicy(SharedRateLimitPolicy, context => RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 120, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 })));
        return services;
    }
}
