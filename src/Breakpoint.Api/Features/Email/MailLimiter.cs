namespace Breakpoint.Api.Features.Email;

/// <summary>
/// Keeps the public forms from being used to flood somebody's inbox or to spend the mail quota: one message per address
/// (and purpose, when the caller puts it into the key) every <see cref="PerAddress"/>, and a total per day. In memory, like the other limits: one instance (ADR-036).
/// </summary>
public sealed class MailLimiter(TimeProvider clock, int maxPerDay)
{
    public static readonly TimeSpan PerAddress = TimeSpan.FromMinutes(5);

    private readonly Lock _lock = new();
    private readonly List<(string Address, DateTimeOffset At)> _sent = [];

    public enum Decision
    {
        Send,
        TooSoon,
        DailyLimit,
    }

    public Decision TryTake(string address)
    {
        var now = clock.GetUtcNow();
        lock (_lock)
        {
            _sent.RemoveAll(s => s.At <= now.AddDays(-1));
            if (_sent.Exists(s => Same(s.Address, address) && s.At > now - PerAddress))
            {
                return Decision.TooSoon;
            }

            if (_sent.Count >= maxPerDay)
            {
                return Decision.DailyLimit;
            }

            _sent.Add((address, now));
            return Decision.Send;
        }
    }

    /// <summary>The message was not sent after all, so the address may try again at once.</summary>
    public void GiveBack(string address)
    {
        lock (_lock)
        {
            var last = _sent.FindLastIndex(s => Same(s.Address, address));
            if (last >= 0)
            {
                _sent.RemoveAt(last);
            }
        }
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
