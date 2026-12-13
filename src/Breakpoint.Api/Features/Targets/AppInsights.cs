using System.Diagnostics.CodeAnalysis;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Breakpoint.Api.Features.Targets;

/// <summary>The target's App Insights component (F-14): its validated resource id and the portal link built from it (ADR-040).</summary>
public static partial class AppInsights
{
    public const int MaxResourceIdLength = 500;

    // Resource group: 1–90 of letters, digits, _ - . ( ); component name: 1–255 of the same (Azure naming rules).
    [GeneratedRegex(
        @"^/subscriptions/[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}/resourceGroups/[\w\-.()]{1,90}/providers/microsoft\.insights/components/[\w\-.()]{1,255}$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ResourceIdPattern();

    /// <summary>
    /// Accepts what the portal shows as the component's "Resource ID"; null or blank means "none".
    /// Only this shape is stored, so the link built from it always points at the portal.
    /// </summary>
    public static bool TryParseResourceId(string? input, out string? resourceId, [NotNullWhen(false)] out string? error)
    {
        resourceId = null;
        error = null;
        var trimmed = input?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return true;
        }

        if (trimmed.Length > MaxResourceIdLength || !ResourceIdPattern().IsMatch(trimmed))
        {
            error = "Enter the Resource ID of an Application Insights component: /subscriptions/{id}/resourceGroups/{group}/providers/microsoft.insights/components/{name} (Properties or JSON View in the portal).";
            return false;
        }

        resourceId = trimmed;
        return true;
    }

    /// <summary>
    /// A portal Logs link scoped to the component, with the time span set and a ready query: the target's own
    /// requests and dependencies by operation, slowest first. The portal opens it with the viewer's own access.
    /// </summary>
    public static string BuildLogsLink(string resourceId, DateTimeOffset from, DateTimeOffset to)
    {
        var start = Iso(from);
        var end = Iso(to);
        var query = string.Join('\n',
            "// Breakpoint: the target's side of the load test window",
            "union requests, dependencies",
            $"| where timestamp between (datetime({start}) .. datetime({end}))",
            // Targets sample their telemetry under load (Slowshop keeps 5 traces/s): each row stands for itemCount calls.
            "| summarize calls = sum(itemCount), failed = sumif(itemCount, success == false), p95Ms = round(percentile(duration, 95), 1) by itemType, name",
            "| order by p95Ms desc");
        var scope = JsonSerializer.Serialize(new { resources = new[] { new { resourceId } } });

        // The portal's share-link scheme (not a documented contract, ADR-040): the query is gzip + base64.
        return "https://portal.azure.com/#blade/Microsoft_OperationsManagementSuite_Workspace/AnalyticsBlade"
            + "/initiator/AnalyticsShareLinkToQuery/isQueryEditorVisible/true"
            + "/scope/" + Uri.EscapeDataString(scope)
            + "/query/" + Uri.EscapeDataString(Compress(query))
            + "/isQueryBase64Compressed/true"
            + "/timespanInIsoFormat/" + Uri.EscapeDataString($"{start}/{end}");
    }

    private static string Iso(DateTimeOffset value) => value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture);

    private static string Compress(string text)
    {
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionLevel.Optimal, leaveOpen: true))
        {
            gzip.Write(Encoding.UTF8.GetBytes(text));
        }

        return Convert.ToBase64String(buffer.ToArray());
    }
}
