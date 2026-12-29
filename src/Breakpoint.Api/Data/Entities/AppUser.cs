using Microsoft.AspNetCore.Identity;

namespace Breakpoint.Api.Data.Entities;

/// <summary>An account. The email doubles as the Identity user name.</summary>
public sealed class AppUser : IdentityUser<Guid>
{
    public AppUser()
    {
        // Version 7 GUIDs are time-ordered, so inserts append to the clustered index (§8.1).
        Id = Guid.CreateVersion7();
        SecurityStamp = Guid.NewGuid().ToString();
    }

    public required string DisplayName { get; set; }

    /// <summary>
    /// Switched off by an administrator, as opposed to locked for some minutes after wrong passwords: that one anybody
    /// can cause, so only this one stops CI tokens and runs.
    /// </summary>
    public bool IsDisabled => LockoutEnd == DisabledUntil;

    /// <summary>Identity's own lockout, without an end.</summary>
    public static readonly DateTimeOffset DisabledUntil = DateTimeOffset.MaxValue;
}
