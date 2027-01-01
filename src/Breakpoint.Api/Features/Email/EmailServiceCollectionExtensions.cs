using System.Net.Mail;

namespace Breakpoint.Api.Features.Email;

internal static class EmailServiceCollectionExtensions
{
    /// <summary>Email is optional: without <c>Email:SmtpHost</c> the features that need it stay off (ADR-064).</summary>
    public static IServiceCollection AddEmail(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        var options = configuration.GetSection(EmailOptions.Section).Get<EmailOptions>() ?? new EmailOptions();
        if (options.IsConfigured)
        {
            Validate(options, local: environment.IsDevelopment() || environment.IsEnvironment("Testing"));
        }

        services.AddSingleton(options);
        services.AddSingleton<IEmailSender>(new SmtpEmailSender(options));
        services.AddSingleton(sp => new MailLimiter(sp.GetRequiredService<TimeProvider>(), options.MaxPerDay));
        return services;
    }

    /// <summary>Half a configuration would show a form that can never send its message: better not to start.</summary>
    private static void Validate(EmailOptions options, bool local)
    {
        if (!Uri.TryCreate(options.PublicUrl, UriKind.Absolute, out var url) || (url.Scheme != Uri.UriSchemeHttps && !(local && url.Scheme == Uri.UriSchemeHttp)))
        {
            throw new InvalidOperationException("Email:SmtpHost needs Email:PublicUrl, the https address of this site.");
        }

        if (!MailAddress.TryCreate(options.From, out _))
        {
            throw new InvalidOperationException("Email:SmtpHost needs a valid Email:From.");
        }

        if (!options.UseTls && !local)
        {
            throw new InvalidOperationException("Email:UseTls can only be off in Development and Testing.");
        }
    }
}
