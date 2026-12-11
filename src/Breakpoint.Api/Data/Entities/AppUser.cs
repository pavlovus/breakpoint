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
}
