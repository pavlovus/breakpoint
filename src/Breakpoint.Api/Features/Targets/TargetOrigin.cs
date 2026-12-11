using System.Diagnostics.CodeAnalysis;
using System.Net;

namespace Breakpoint.Api.Features.Targets;

/// <summary>Parses user input into a canonical origin <c>scheme://host[:port]</c> (FR-03 AC1, AC2).</summary>
public static class TargetOrigin
{
    public static bool TryParse(string? input, TargetOptions options, [NotNullWhen(true)] out string? origin, [NotNullWhen(false)] out string? error)
    {
        origin = null;
        if (!Uri.TryCreate(input?.Trim(), UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            error = "Enter an absolute URL such as https://shop.example.com.";
            return false;
        }

        if (uri.Scheme == Uri.UriSchemeHttp && !options.AllowHttp)
        {
            error = "Only https targets are allowed.";
            return false;
        }

        if (uri.UserInfo.Length > 0)
        {
            error = "The URL must not contain a user name or password.";
            return false;
        }

        if (uri.AbsolutePath != "/" || uri.Query.Length > 0 || uri.Fragment.Length > 0)
        {
            error = "Enter only the origin (scheme, host and port). Paths belong in scenario steps.";
            return false;
        }

        if (!options.EffectivePorts.Contains(uri.Port))
        {
            error = $"Port {uri.Port} is not allowed. Allowed ports: {string.Join(", ", options.EffectivePorts)}.";
            return false;
        }

        // A literal IP can be judged now for a friendly error. Host names are judged at connect time,
        // every time, because their DNS answers can change (GuardedConnect).
        if (IPAddress.TryParse(uri.DnsSafeHost, out var address) && !options.Guard.IsAllowed(address))
        {
            error = $"{address} is not a public address. Only public targets can be tested.";
            return false;
        }

        // IdnHost: lower-case, punycode for international names, brackets for IPv6.
        origin = uri.IsDefaultPort ? $"{uri.Scheme}://{uri.IdnHost}" : $"{uri.Scheme}://{uri.IdnHost}:{uri.Port}";
        error = null;
        return true;
    }
}
