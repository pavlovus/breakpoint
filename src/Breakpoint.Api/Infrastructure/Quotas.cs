namespace Breakpoint.Api.Infrastructure;

/// <summary>
/// How much one account can store (<c>Quotas</c> section, F-22). Generous for real use; they keep a single account from
/// filling a 32 GB database. Checked before the insert without a lock: two requests at once may go one over.
/// </summary>
public sealed class Quotas
{
    public const string Section = "Quotas";

    public int MaxProjectsPerUser { get; set; } = 20;

    public int MaxTargetsPerProject { get; set; } = 20;

    public int MaxScenariosPerProject { get; set; } = 50;
}
