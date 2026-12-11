namespace Breakpoint.Api.IntegrationTests.Infrastructure;

/// <summary>A clock the test moves by hand (expiry checks without waiting 30 days).</summary>
public sealed class TestClock : TimeProvider
{
    private DateTimeOffset _now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}
