using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace Breakpoint.Api.Features.Ci;

/// <summary>
/// CI tokens (FR-10 AC1, ADR-037): <c>bp_&lt;prefix&gt;_&lt;secret&gt;</c>. The prefix (12 hex chars, 48 random bits) is
/// stored in clear to find the row; the secret (256 random bits) is never stored, only the SHA-256 of the whole token.
/// A fast hash is right for random tokens (nothing to brute-force), as for agent keys.
/// </summary>
public static class CiTokenSecrets
{
    public const string Marker = "bp_";
    public const int PrefixLength = 12;

    /// <summary>Marker + prefix + "_" + 43 base64url chars.</summary>
    private const int TokenLength = 3 + PrefixLength + 1 + 43;

    public static (string Token, string Prefix) Generate()
    {
        // Hex, not base64url: the prefix must not contain the "_" separator.
        var prefix = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(PrefixLength / 2));
        return ($"{Marker}{prefix}_{Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32))}", prefix);
    }

    /// <summary>The prefix of a well-formed token; false for anything else (without looking it up).</summary>
    public static bool TryGetPrefix(string token, out string prefix)
    {
        prefix = string.Empty;
        if (token is null || token.Length != TokenLength || !token.StartsWith(Marker, StringComparison.Ordinal) || token[Marker.Length + PrefixLength] != '_')
        {
            return false;
        }

        var candidate = token.AsSpan(Marker.Length, PrefixLength);
        foreach (var c in candidate)
        {
            if (!char.IsAsciiHexDigitLower(c))
            {
                return false;
            }
        }

        prefix = candidate.ToString();
        return true;
    }

    public static byte[] Hash(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));

    /// <summary>Constant time, so response timing doesn't reveal how much of a guess was right.</summary>
    public static bool Matches(string token, byte[] storedHash) => CryptographicOperations.FixedTimeEquals(Hash(token), storedHash);
}
