using System.Net;
using System.Net.Mail;
using System.Net.Sockets;

namespace Breakpoint.Api.Features.Email;

public interface IEmailSender
{
    /// <exception cref="EmailException">The message was not handed over.</exception>
    Task SendAsync(string to, string subject, string body, CancellationToken cancellationToken);
}

public sealed class EmailException(string message, Exception inner) : Exception(message, inner);

/// <summary>The <c>Email</c> configuration section: any provider's SMTP submission endpoint (ADR-054).</summary>
public sealed class EmailOptions
{
    public const string Section = "Email";

    public bool IsConfigured => !string.IsNullOrWhiteSpace(SmtpHost);

    public string? SmtpHost { get; set; }

    public int SmtpPort { get; set; } = 587;

    public string? User { get; set; }

    /// <summary>From Key Vault / user-secrets, never from the repository.</summary>
    public string? Password { get; set; }

    public string? From { get; set; }

    /// <summary>STARTTLS. Off only for a local test server.</summary>
    public bool UseTls { get; set; } = true;

    /// <summary>
    /// Where the links in the messages point. Configured, not taken from the request: a forged Host header would
    /// otherwise put a stranger's site into our email.
    /// </summary>
    public string? PublicUrl { get; set; }

    public string SiteUrl => PublicUrl!.TrimEnd('/');

    /// <summary>All messages together; the provider's free quota is the usual reason.</summary>
    public int MaxPerDay { get; set; } = 100;
}

/// <summary>Plain text over SMTP with what .NET has: a handful of messages a day needs no provider SDK.</summary>
public sealed class SmtpEmailSender(EmailOptions options) : IEmailSender
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    public async Task SendAsync(string to, string subject, string body, CancellationToken cancellationToken)
    {
        using var client = new SmtpClient(options.SmtpHost!, options.SmtpPort) { EnableSsl = options.UseTls };
        if (!string.IsNullOrEmpty(options.User))
        {
            client.Credentials = new NetworkCredential(options.User, options.Password);
        }

        using var message = new MailMessage(new MailAddress(options.From!, "Breakpoint"), new MailAddress(to)) { Subject = subject, Body = body };
        // SmtpClient.Timeout only covers the synchronous methods.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        try
        {
            await client.SendMailAsync(message, timeout.Token);
        }
        catch (Exception ex) when (ex is SmtpException or IOException or SocketException
            || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            // Not the original text: a server's answer can quote the recipient, and addresses stay out of logs (§17).
            throw new EmailException(ex is SmtpException smtp ? $"SMTP status {smtp.StatusCode}." : $"{ex.GetType().Name}.", ex);
        }
    }
}
