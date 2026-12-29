using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using Breakpoint.Api.Data.Entities;
using Breakpoint.Api.Infrastructure;
using Breakpoint.Engine.Safety;

namespace Breakpoint.Api.Features.Targets;

/// <summary>
/// Proves that the owner controls a target. By file: fetches
/// <c>&lt;origin&gt;/.well-known/breakpoint-verification.txt</c> and checks it contains the token (FR-03 AC3). By DNS:
/// see <see cref="VerifyDnsAsync"/>. Uses the same guarded connect as load traffic (FR-03 AC5); no redirects, 5 s, max 1 KB.
/// Every failure becomes a sentence the user can act on (FR-03 AC7).
/// </summary>
public sealed partial class TargetVerifier(IHttpClientFactory httpClientFactory, IDnsTxtLookup dns, PlatformMetrics metrics, ILogger<TargetVerifier> logger)
{
    public const string HttpClientName = "target-verifier";
    public const string FilePath = "/.well-known/breakpoint-verification.txt";
    public const string DnsPrefix = "_breakpoint-verify.";
    public const int MaxFileBytes = 1024;
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    /// <summary>Null for an IP address, which has no name to put a record under.</summary>
    public static string? DnsName(string origin) =>
        new Uri(origin) is { HostNameType: UriHostNameType.Dns } uri ? DnsPrefix + uri.IdnHost : null;

    public async Task<VerificationResult> VerifyAsync(string origin, string token, VerificationMethod method, CancellationToken cancellationToken)
    {
        var result = await CheckAsync(origin, token, method, cancellationToken);
        if (!result.Success)
        {
            metrics.VerificationFailed(method);
        }

        return result;
    }

    private async Task<VerificationResult> CheckAsync(string origin, string token, VerificationMethod method, CancellationToken cancellationToken)
    {
        try
        {
            return method == VerificationMethod.DnsTxt
                ? await VerifyDnsAsync(origin, token, cancellationToken)
                : await VerifyFileAsync(origin + FilePath, token, cancellationToken);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Failed($"No answer within {Timeout.TotalSeconds:0} seconds.");
        }
        catch (HttpRequestException ex)
        {
            return Failed(Describe(ex, new Uri(origin).Host));
        }
    }

    /// <summary>
    /// The record proves control of the domain, not of the server it points to (ADR-052): anyone can point their own
    /// name at a stranger's address. So the origin must also answer with a certificate for this host, which the
    /// handler checks in the TLS handshake; what it answers does not matter.
    /// </summary>
    private async Task<VerificationResult> VerifyDnsAsync(string origin, string token, CancellationToken cancellationToken)
    {
        if (DnsName(origin) is not { } name)
        {
            return Failed("An IP address can't be verified by DNS. Use the file instead.");
        }

        IReadOnlyList<string> records;
        try
        {
            records = await dns.GetTxtAsync(name, cancellationToken);
        }
        catch (DnsLookupException ex)
        {
            return Failed($"The TXT record {name} could not be read (DNS): {ex.Message}");
        }

        if (records.Count == 0)
        {
            return Failed($"There is no TXT record {name}. A new record can take some minutes to become visible.");
        }

        if (!records.Any(r => r.Contains(token, StringComparison.Ordinal)))
        {
            return Failed($"Token mismatch: the TXT record {name} does not contain this target's verification token.");
        }

        using var client = httpClientFactory.CreateClient(HttpClientName);
        using var response = await client.GetAsync(origin + "/", HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        return VerificationResult.Verified;
    }

    private async Task<VerificationResult> VerifyFileAsync(string url, string token, CancellationToken cancellationToken)
    {
        using var client = httpClientFactory.CreateClient(HttpClientName);
        using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

        if ((int)response.StatusCode is >= 300 and < 400)
        {
            return Failed($"{url} redirects to {response.Headers.Location}. Redirects are not followed: serve the file at this exact URL.");
        }

        if (!response.IsSuccessStatusCode)
        {
            return Failed($"{url} returned {(int)response.StatusCode} {response.ReasonPhrase}.");
        }

        if (response.Content.Headers.ContentLength > MaxFileBytes)
        {
            return Failed($"The file is larger than {MaxFileBytes} bytes.");
        }

        var content = await ReadLimitedAsync(response, cancellationToken);
        if (content is null)
        {
            return Failed($"The file is larger than {MaxFileBytes} bytes.");
        }

        return content.Contains(token, StringComparison.Ordinal)
            ? VerificationResult.Verified
            : Failed("Token mismatch: the file does not contain this target's verification token.");
    }

    private static async Task<string?> ReadLimitedAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        // Content-Length can be missing (chunked) or lie, so the limit is enforced while reading.
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var buffer = new byte[MaxFileBytes + 1];
        var total = 0;
        int read;
        while (total < buffer.Length && (read = await stream.ReadAsync(buffer.AsMemory(total), cancellationToken)) > 0)
        {
            total += read;
        }

        return total > MaxFileBytes ? null : Encoding.UTF8.GetString(buffer, 0, total);
    }

    private static string Describe(HttpRequestException ex, string host) => ex.InnerException switch
    {
        BlockedAddressException blocked => blocked.Message,
        SocketException { SocketErrorCode: SocketError.HostNotFound or SocketError.NoData } => $"{host} could not be resolved (DNS).",
        SocketException { SocketErrorCode: SocketError.ConnectionRefused } => $"{host} refused the connection.",
        SocketException { SocketErrorCode: SocketError.TimedOut } => $"Connecting to {host} timed out.",
        AuthenticationException => $"TLS handshake with {host} failed (invalid or untrusted certificate?).",
        _ => $"Could not connect to {host}: {ex.Message}",
    };

    private VerificationResult Failed(string error)
    {
        LogFailed(error);
        return new VerificationResult(false, error);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Target verification failed: {Error}")]
    private partial void LogFailed(string error);
}

public sealed record VerificationResult(bool Success, string? Error)
{
    public static readonly VerificationResult Verified = new(true, null);
}
