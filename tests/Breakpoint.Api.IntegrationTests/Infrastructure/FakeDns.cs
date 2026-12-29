using Breakpoint.Api.Features.Targets;

namespace Breakpoint.Api.IntegrationTests.Infrastructure;

/// <summary>TXT records in memory; <see cref="Broken"/>: DNS does not answer.</summary>
public sealed class FakeDns : IDnsTxtLookup
{
    public Dictionary<string, string[]> Records { get; } = [];

    public bool Broken { get; set; }

    public Task<IReadOnlyList<string>> GetTxtAsync(string name, CancellationToken cancellationToken) =>
        Broken ? throw new DnsLookupException("SERVFAIL") : Task.FromResult<IReadOnlyList<string>>(Records.GetValueOrDefault(name, []));
}
