using Breakpoint.Api.Data;
using Breakpoint.Api.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Breakpoint.Api.Infrastructure;

/// <summary>
/// The global stop (FR-12 AC4), persisted as <c>PlatformSetting KillSwitch</c> and cached after the first
/// read, so the hot paths (metrics every second, job polling) don't query it (ADR-034, single instance).
/// </summary>
public sealed class KillSwitch
{
    public const string SettingKey = "KillSwitch";
    private volatile StrongBox? _cached;

    public async ValueTask<bool> IsOnAsync(AppDbContext db, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        if (_cached is { } cached)
        {
            return cached.On;
        }

        var value = await db.PlatformSettings.AsNoTracking()
            .Where(s => s.Key == SettingKey).Select(s => s.Value).SingleOrDefaultAsync(cancellationToken);
        var on = value == "true";
        _cached = new StrongBox(on);
        return on;
    }

    /// <summary>
    /// Stages the new value; the caller saves changes and then calls <see cref="Remember"/>, so a failed save
    /// never leaves the cache disagreeing with the database.
    /// </summary>
    public async Task SetAsync(AppDbContext db, bool on, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var setting = await db.PlatformSettings.SingleOrDefaultAsync(s => s.Key == SettingKey, cancellationToken);
        if (setting is null)
        {
            db.PlatformSettings.Add(new PlatformSetting { Key = SettingKey, Value = on ? "true" : "false" });
        }
        else
        {
            setting.Value = on ? "true" : "false";
        }
    }

    /// <summary>Updates the cache after the value was saved.</summary>
    public void Remember(bool on) => _cached = new StrongBox(on);

    private sealed record StrongBox(bool On);
}
