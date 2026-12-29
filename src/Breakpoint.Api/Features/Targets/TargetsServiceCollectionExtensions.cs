using System.Security.Claims;
using System.Threading.RateLimiting;
using Breakpoint.Engine.Safety;
using DnsClient;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace Breakpoint.Api.Features.Targets;

internal static class TargetsServiceCollectionExtensions
{
    public static IServiceCollection AddTargets(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        var options = configuration.GetSection(TargetOptions.Section).Get<TargetOptions>() ?? new TargetOptions();

        // Belt and braces for §0.2 rule 7: a misconfigured production app must not start rather than
        // quietly allow loopback (the agent host itself) as a target.
        if ((options.AllowLoopback || options.AllowHttp) && !environment.IsDevelopment() && !environment.IsEnvironment("Testing"))
        {
            throw new InvalidOperationException("Targets:AllowLoopback and Targets:AllowHttp are only allowed in Development and Testing.");
        }

        services.Configure<TargetOptions>(configuration.GetSection(TargetOptions.Section));

        services.AddHttpClient(TargetVerifier.HttpClientName, client => client.Timeout = TargetVerifier.Timeout)
            .ConfigurePrimaryHttpMessageHandler(sp =>
                GuardedConnect.CreateHandler(sp.GetRequiredService<IOptions<TargetOptions>>().Value.Guard, TargetVerifier.Timeout));
        services.AddSingleton<IDnsTxtLookup>(_ => new DnsTxtLookup(new LookupClient(DnsTxtLookup.Configure(new LookupClientOptions()))));
        services.AddScoped<TargetVerifier>();

        // Verification makes the platform send a request somewhere: per-user limit so it can't be used
        // as a request cannon (§17).
        services.Configure<RateLimiterOptions>(limiter => limiter.AddPolicy(TargetsController.VerifyRateLimitPolicy, context =>
            RateLimitPartition.GetFixedWindowLimiter(
                context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "anonymous",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 })));

        return services;
    }
}
