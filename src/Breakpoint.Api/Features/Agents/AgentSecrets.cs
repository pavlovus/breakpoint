using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Breakpoint.Api.Data.Entities;

namespace Breakpoint.Api.Features.Agents;

/// <summary>
/// Agent keys (FR-11 AC1–2, §17): 256 random bits, shown once, stored as SHA-256. A fast hash is right here,
/// unlike for passwords: the secret is random and long, so there is nothing to brute-force.
/// </summary>
public static class AgentSecrets
{
    public static string Generate() => "bpa_" + Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    public static byte[] Hash(string secret) => SHA256.HashData(Encoding.UTF8.GetBytes(secret));

    /// <summary>Constant time, so response timing doesn't reveal how much of a guess was right.</summary>
    public static bool Matches(string secret, byte[] storedHash) =>
        CryptographicOperations.FixedTimeEquals(Hash(secret), storedHash);
}

/// <summary>
/// Agent id → (hash, enabled) for 5 minutes, so an idle agent's polls and heartbeats don't query SQL (ADR-034).
/// Rotate/disable invalidate the entry at once (single instance).
/// </summary>
public sealed class AgentCredentialCache(TimeProvider clock)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);
    private readonly ConcurrentDictionary<Guid, Entry> _entries = new();

    public bool TryGet(Guid agentId, out byte[] secretHash, out bool isEnabled)
    {
        if (_entries.TryGetValue(agentId, out var entry) && entry.ExpiresAt > clock.GetUtcNow())
        {
            (secretHash, isEnabled) = (entry.SecretHash, entry.IsEnabled);
            return true;
        }

        (secretHash, isEnabled) = ([], false);
        return false;
    }

    public void Set(Agent agent)
    {
        ArgumentNullException.ThrowIfNull(agent);
        _entries[agent.Id] = new Entry(agent.SecretHash, agent.IsEnabled, clock.GetUtcNow() + Lifetime);
    }

    public void Invalidate(Guid agentId) => _entries.TryRemove(agentId, out _);

    private sealed record Entry(byte[] SecretHash, bool IsEnabled, DateTimeOffset ExpiresAt);
}

/// <summary>Latest heartbeat per agent, in memory (ADR-034). "Online" = heartbeat younger than the timeout (FR-11 AC3).</summary>
public sealed class AgentPresence
{
    private readonly ConcurrentDictionary<Guid, AgentHeartbeat> _heartbeats = new();

    /// <summary>Stores the heartbeat; true when it is worth persisting (first one since start, or a new version).</summary>
    public bool Record(Guid agentId, AgentHeartbeat heartbeat)
    {
        var persist = true;
        _heartbeats.AddOrUpdate(
            agentId,
            heartbeat,
            (_, previous) =>
            {
                persist = previous.Version != heartbeat.Version;
                return heartbeat;
            });
        return persist;
    }

    public IEnumerable<KeyValuePair<Guid, AgentHeartbeat>> All => _heartbeats;

    public AgentHeartbeat? Get(Guid agentId) => _heartbeats.TryGetValue(agentId, out var heartbeat) ? heartbeat : null;
}

public sealed record AgentHeartbeat(DateTimeOffset At, string Version, double CpuPercent, long MemoryMb, int OpenSockets, Guid? CurrentRunId);
