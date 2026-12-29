using DnsClient;

namespace Breakpoint.Api.Features.Targets;

/// <summary>Reads TXT records (F-17). An interface, because a test can't publish records in the real DNS.</summary>
public interface IDnsTxtLookup
{
    /// <summary>The records at <paramref name="name"/>, empty when there are none.</summary>
    /// <exception cref="DnsLookupException">DNS did not answer.</exception>
    Task<IReadOnlyList<string>> GetTxtAsync(string name, CancellationToken cancellationToken);
}

public sealed class DnsLookupException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>The system's DNS servers through DnsClient: .NET itself only resolves addresses.</summary>
public sealed class DnsTxtLookup(ILookupClient client) : IDnsTxtLookup
{
    /// <summary>No cache of our own: "Verify now" after publishing a record must see it as soon as the resolver does.</summary>
    public static LookupClientOptions Configure(LookupClientOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.UseCache = false;
        options.Timeout = TimeSpan.FromSeconds(2);
        options.Retries = 1;
        return options;
    }

    public async Task<IReadOnlyList<string>> GetTxtAsync(string name, CancellationToken cancellationToken)
    {
        try
        {
            // The trailing dot: an absolute name, no search suffixes.
            var response = await client.QueryAsync(name.TrimEnd('.') + ".", QueryType.TXT, cancellationToken: cancellationToken);
            return response.HasError && response.Header.ResponseCode != DnsHeaderResponseCode.NotExistentDomain
                ? throw new DnsLookupException(response.ErrorMessage)
                // A long record is sent as several strings that belong together.
                : [.. response.Answers.TxtRecords().Select(r => string.Concat(r.Text))];
        }
        catch (DnsResponseException ex)
        {
            // Not its message: that names our DNS server, and the owner of the target reads this.
            throw new DnsLookupException("the DNS server did not answer.", ex);
        }
        catch (ArgumentException ex)
        {
            // The prefix can push a long host name over DNS's 255 characters.
            throw new DnsLookupException("the name is not valid in DNS.", ex);
        }
    }
}
