using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;

namespace Breakpoint.Api.Features.Sharing;

/// <summary>Share link tokens: <c>bps_</c> + 256 random bits in base64url (ADR-041).</summary>
public static class ShareTokens
{
    private const string Marker = "bps_";

    /// <summary>32 bytes are 43 base64url characters without padding.</summary>
    public const int Length = 4 + 43;

    public static string Generate() => Marker + Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    /// <summary>
    /// Hashes a well-formed token. A malformed one gets no database query, and the caller answers it the
    /// same way as an unknown or revoked one.
    /// </summary>
    public static bool TryHash(string? token, [NotNullWhen(true)] out byte[]? hash)
    {
        hash = null;
        if (token is not { Length: Length } || !token.StartsWith(Marker, StringComparison.Ordinal) || !Base64Url.IsValid(token.AsSpan(Marker.Length)))
        {
            return false;
        }

        hash = Hash(token);
        return true;
    }

    public static byte[] Hash(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));
}
