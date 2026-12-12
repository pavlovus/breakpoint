namespace Breakpoint.Agent;

/// <summary>
/// Bound from the <c>Agent</c> section. On the VM the values come from <c>/etc/breakpoint-agent/agent.env</c>
/// (<c>Agent__ControlPlaneUrl</c>, <c>Agent__Id</c>, <c>Agent__Secret</c>; root:bpagent 0640, §13.2).
/// </summary>
public sealed class AgentOptions
{
    public const string Section = "Agent";

    /// <summary>e.g. <c>https://app-breakpoint-pv7002.azurewebsites.net/</c>.</summary>
    public Uri? ControlPlaneUrl { get; set; }

    public Guid Id { get; set; }

    /// <summary>Shown once by the Admin at registration. Never logged.</summary>
    public string Secret { get; set; } = string.Empty;

    public int HeartbeatIntervalSeconds { get; set; } = 10;

    /// <summary>FR-06 AC6: without a successful metrics post for this long, the agent stops the run.</summary>
    public int ControlPlaneUnreachableSeconds { get; set; } = 20;

    /// <summary>After the run stopped, how long to keep trying to deliver the last metrics and the finish report.</summary>
    public int FinalDeliverySeconds { get; set; } = 30;

    /// <summary>Loopback targets for local development (a Slowshop on this machine). Refused outside Development.</summary>
    public bool AllowLoopbackTargets { get; set; }

    /// <summary>
    /// "idle" or "running &lt;runId&gt;", read by <c>deploy.sh</c> so it never restarts the agent mid-run (§14.3).
    /// Null = not written (local runs, tests).
    /// </summary>
    public string? StateFilePath { get; set; }

    /// <summary>Header value of every request: <c>Agent &lt;id&gt;.&lt;secret&gt;</c>.</summary>
    public string AuthorizationParameter => $"{Id}.{Secret}";

    public IEnumerable<string> Validate(bool isDevelopment)
    {
        if (ControlPlaneUrl is null || !ControlPlaneUrl.IsAbsoluteUri)
        {
            yield return "Agent:ControlPlaneUrl must be an absolute URL.";
        }
        else if (ControlPlaneUrl.Scheme != Uri.UriSchemeHttps && !isDevelopment)
        {
            // The agent secret travels in a header: never over plain http outside a laptop.
            yield return "Agent:ControlPlaneUrl must use https.";
        }

        if (Id == Guid.Empty)
        {
            yield return "Agent:Id is required.";
        }

        if (string.IsNullOrWhiteSpace(Secret))
        {
            yield return "Agent:Secret is required.";
        }

        if (HeartbeatIntervalSeconds < 1 || ControlPlaneUnreachableSeconds < 1 || FinalDeliverySeconds < 1)
        {
            yield return "Agent intervals must be at least 1 second.";
        }

        if (AllowLoopbackTargets && !isDevelopment)
        {
            yield return "Agent:AllowLoopbackTargets is only allowed in Development.";
        }
    }
}
