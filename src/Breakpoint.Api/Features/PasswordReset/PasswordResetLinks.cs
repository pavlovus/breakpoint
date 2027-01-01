using System.Globalization;
using System.Security.Cryptography;
using Breakpoint.Api.Data.Entities;
using Microsoft.AspNetCore.DataProtection;

namespace Breakpoint.Api.Features.PasswordReset;

/// <summary>
/// The token of a reset link (ADR-064): encrypted and signed, with the account, the expiry and the account's security
/// stamp. Every password change and every disable/enable replaces the stamp, so a link works once and nothing is stored.
/// </summary>
public sealed class PasswordResetLinks(IDataProtectionProvider protection, TimeProvider clock)
{
    /// <summary>An emailed link is opened at once; anybody who can read the mailbox later should find it dead.</summary>
    public static readonly TimeSpan EmailLifetime = TimeSpan.FromHours(1);

    /// <summary>A link an administrator passes on by hand may wait until the next day.</summary>
    public static readonly TimeSpan AdminLifetime = TimeSpan.FromHours(24);

    private readonly IDataProtector _protector = protection.CreateProtector("Breakpoint.PasswordReset.v1");

    public (string Token, DateTimeOffset ExpiresAt) Create(AppUser user, TimeSpan lifetime)
    {
        var expiresAt = clock.GetUtcNow() + lifetime;
        return (_protector.Protect($"{expiresAt.ToUnixTimeSeconds()}|{user.Id}|{user.SecurityStamp}"), expiresAt);
    }

    /// <summary>Null when it was not made here or has expired. The caller compares the stamp with the account's.</summary>
    public (Guid UserId, string SecurityStamp)? Read(string token)
    {
        try
        {
            var parts = _protector.Unprotect(token).Split('|', 3);
            return long.Parse(parts[0], CultureInfo.InvariantCulture) > clock.GetUtcNow().ToUnixTimeSeconds() ? (Guid.Parse(parts[1]), parts[2]) : null;
        }
        catch (CryptographicException)
        {
            return null;
        }
    }
}
