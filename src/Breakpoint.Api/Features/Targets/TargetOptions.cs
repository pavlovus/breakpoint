using Breakpoint.Engine.Safety;

namespace Breakpoint.Api.Features.Targets;

/// <summary>Bound from the <c>Targets</c> section. Production uses the defaults (FR-03 AC2).</summary>
public sealed class TargetOptions
{
    public const string Section = "Targets";

    /// <summary>Plain http targets, for local development only.</summary>
    public bool AllowHttp { get; set; }

    /// <summary>Loopback targets (a local Slowshop, test servers). Refused outside Development/Testing.</summary>
    public bool AllowLoopback { get; set; }

    /// <summary>Null means 443 and 80. (A default array would be appended to, not replaced, by configuration binding.)</summary>
    public int[]? AllowedPorts { get; set; }

    public int VerificationValidityDays { get; set; } = 30;

    public IReadOnlyCollection<int> EffectivePorts => AllowedPorts is { Length: > 0 } ports ? ports : [443, 80];

    public AddressGuard Guard => AllowLoopback ? AddressGuard.PublicOrLoopback : AddressGuard.PublicOnly;
}
