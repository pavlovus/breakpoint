namespace Breakpoint.Api.Data.Entities;

/// <summary>Global key/value switch, e.g. <c>KillSwitch=true</c> (§7.1, FR-12 AC4).</summary>
public sealed class PlatformSetting
{
    public required string Key { get; set; }

    public required string Value { get; set; }
}
