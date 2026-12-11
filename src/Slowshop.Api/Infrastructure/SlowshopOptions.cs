namespace Slowshop.Api.Infrastructure;

/// <summary>App setting <c>Demo__Regression</c>: switches on the regression the CI gate must catch (FR-10 AC5).</summary>
public sealed class DemoOptions
{
    public const string Section = "Demo";

    public bool Regression { get; set; }
}

/// <summary>App setting <c>Verification__Token</c>: the token Breakpoint generated for this target (FR-03 AC3).</summary>
public sealed class VerificationOptions
{
    public const string Section = "Verification";

    public string? Token { get; set; }
}
