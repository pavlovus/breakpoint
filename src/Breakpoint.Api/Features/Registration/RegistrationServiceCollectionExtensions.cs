using System.Threading.RateLimiting;
using Breakpoint.Api.Features.Email;
using Microsoft.AspNetCore.RateLimiting;

namespace Breakpoint.Api.Features.Registration;

/// <summary>The <c>Registration</c> configuration section (F-22). Closed unless switched on (ADR-027).</summary>
public sealed class RegistrationOptions
{
    public const string Section = "Registration";

    public bool Enabled { get; set; }

    /// <summary>Accounts on this instance, whoever created them; then registration closes by itself.</summary>
    public int MaxUsers { get; set; } = 50;
}

internal static class RegistrationServiceCollectionExtensions
{
    public const string RateLimitPolicy = "register";

    public static IServiceCollection AddRegistration(this IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection(RegistrationOptions.Section).Get<RegistrationOptions>() ?? new RegistrationOptions();
        if (options.Enabled && string.IsNullOrWhiteSpace(configuration[$"{EmailOptions.Section}:{nameof(EmailOptions.SmtpHost)}"]))
        {
            throw new InvalidOperationException("Registration:Enabled needs Email:SmtpHost.");
        }

        services.AddSingleton(options);

        var perHour = configuration.GetValue("RateLimiting:RegisterPermitsPerHour", 10);
        services.Configure<RateLimiterOptions>(limiter => limiter.AddPolicy(RateLimitPolicy, context =>
            RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = perHour, Window = TimeSpan.FromHours(1), QueueLimit = 0 })));
        return services;
    }
}
