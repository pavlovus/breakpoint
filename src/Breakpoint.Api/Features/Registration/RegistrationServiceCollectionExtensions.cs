using System.Net.Mail;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace Breakpoint.Api.Features.Registration;

/// <summary>The <c>Registration</c> configuration section (F-22). Closed unless switched on (ADR-027).</summary>
public sealed class RegistrationOptions
{
    public const string Section = "Registration";

    public bool Enabled { get; set; }

    /// <summary>
    /// Where the links in the messages point. Configured, not taken from the request: a forged Host header would
    /// otherwise put a stranger's site into our email.
    /// </summary>
    public string? PublicUrl { get; set; }

    /// <summary>Accounts on this instance, whoever created them; then registration closes by itself.</summary>
    public int MaxUsers { get; set; } = 50;

    public int MaxEmailsPerDay { get; set; } = 100;
}

internal static class RegistrationServiceCollectionExtensions
{
    public const string RateLimitPolicy = "register";

    public static IServiceCollection AddRegistration(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        var options = configuration.GetSection(RegistrationOptions.Section).Get<RegistrationOptions>() ?? new RegistrationOptions();
        var email = configuration.GetSection(EmailOptions.Section).Get<EmailOptions>() ?? new EmailOptions();
        if (options.Enabled)
        {
            Validate(options, email, local: environment.IsDevelopment() || environment.IsEnvironment("Testing"));
        }

        services.AddSingleton(options);
        services.AddSingleton<IEmailSender>(new SmtpEmailSender(email));
        services.AddSingleton(sp => new RegistrationMailLimiter(sp.GetRequiredService<TimeProvider>(), options.MaxEmailsPerDay));

        var perHour = configuration.GetValue("RateLimiting:RegisterPermitsPerHour", 10);
        services.Configure<RateLimiterOptions>(limiter => limiter.AddPolicy(RateLimitPolicy, context =>
            RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = perHour, Window = TimeSpan.FromHours(1), QueueLimit = 0 })));
        return services;
    }

    /// <summary>Half a configuration would show a form that can never send its message: better not to start.</summary>
    private static void Validate(RegistrationOptions options, EmailOptions email, bool local)
    {
        if (!Uri.TryCreate(options.PublicUrl, UriKind.Absolute, out var url) || (url.Scheme != Uri.UriSchemeHttps && !(local && url.Scheme == Uri.UriSchemeHttp)))
        {
            throw new InvalidOperationException("Registration:Enabled needs Registration:PublicUrl, the https address of this site.");
        }

        if (string.IsNullOrWhiteSpace(email.SmtpHost) || !MailAddress.TryCreate(email.From, out _))
        {
            throw new InvalidOperationException("Registration:Enabled needs Email:SmtpHost and a valid Email:From.");
        }

        if (!email.UseTls && !local)
        {
            throw new InvalidOperationException("Email:UseTls can only be off in Development and Testing.");
        }
    }
}
