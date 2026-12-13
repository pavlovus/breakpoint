using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Breakpoint.Api.Features.Targets;
using Breakpoint.Api.IntegrationTests.Infrastructure;
using Breakpoint.Contracts.Agents;
using Microsoft.EntityFrameworkCore;

namespace Breakpoint.Api.IntegrationTests;

/// <summary>F-14: the target's App Insights resource id and the portal link built from it (ADR-040).</summary>
[Collection(RunHarness.Collection)]
public sealed class TelemetryLinkTests(SqlServerFixture sql)
{
    private const string ResourceId = "/subscriptions/0b1f6471-1bf0-4dda-aec3-cb9272f09590/resourceGroups/rg-breakpoint/providers/microsoft.insights/components/appi-slowshop";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(ResourceId)]
    [InlineData("  /SUBSCRIPTIONS/0B1F6471-1BF0-4DDA-AEC3-CB9272F09590/resourcegroups/RG_x.(1)/providers/Microsoft.Insights/components/a  ")]
    public void A_component_resource_id_is_accepted(string input)
    {
        Assert.True(AppInsights.TryParseResourceId(input, out var id, out _));
        Assert.Equal(input.Trim(), id);
    }

    [Theory]
    [InlineData("https://portal.azure.com/#@x/resource" + ResourceId)] // a URL, not an id
    [InlineData("javascript:alert(1)")]
    [InlineData("/subscriptions/0b1f6471-1bf0-4dda-aec3-cb9272f09590/resourceGroups/rg/providers/Microsoft.Web/sites/app-slowshop")]
    [InlineData("/subscriptions/not-a-guid/resourceGroups/rg/providers/microsoft.insights/components/a")]
    [InlineData(ResourceId + "/extra")]
    [InlineData("/subscriptions/0b1f6471-1bf0-4dda-aec3-cb9272f09590/resourceGroups/rg/providers/microsoft.insights/components/a b")]
    public void Anything_else_is_refused(string input) =>
        Assert.False(AppInsights.TryParseResourceId(input, out _, out var error) || error is null);

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public void Blank_means_none(string? input)
    {
        Assert.True(AppInsights.TryParseResourceId(input, out var id, out _));
        Assert.Null(id);
    }

    [Fact]
    public void The_link_opens_the_portal_logs_on_the_component_with_the_window_and_a_ready_query()
    {
        var from = new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.FromHours(2));
        var to = from.AddMinutes(4).AddMilliseconds(500);

        var link = Decode(AppInsights.BuildLogsLink(ResourceId, from, to));

        Assert.Equal("https://portal.azure.com/#blade/Microsoft_OperationsManagementSuite_Workspace/AnalyticsBlade", link.Prefix);
        Assert.Equal(ResourceId, JsonDocument.Parse(link.Scope).RootElement.GetProperty("resources")[0].GetProperty("resourceId").GetString());
        Assert.Equal("2026-12-14T08:00:00.000Z/2026-12-14T08:04:00.500Z", link.Timespan);
        Assert.Contains("union requests, dependencies", link.Query, StringComparison.Ordinal);
        // Sampled telemetry: a row stands for itemCount calls, so count() would undercount under load.
        Assert.Contains("calls = sum(itemCount)", link.Query, StringComparison.Ordinal);
        Assert.DoesNotContain("count()", link.Query, StringComparison.Ordinal);
        Assert.Contains("between (datetime(2026-12-14T08:00:00.000Z) .. datetime(2026-12-14T08:04:00.500Z))", link.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_owner_sets_and_clears_the_component_and_nobody_else_can()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var (stranger, _) = await h.Factory.LoginAsNewUserAsync();
        using var _stranger = stranger;
        var url = $"/api/targets/{h.TargetId}/app-insights";

        var set = await h.User.PutAsJsonAsync(url, new { resourceId = " " + ResourceId + " " }, Ct);
        var invalid = await h.User.PutAsJsonAsync(url, new { resourceId = "https://evil.example/" }, Ct);
        var byStranger = await stranger.PutAsJsonAsync(url, new { resourceId = (string?)null }, Ct);
        var afterStranger = await h.User.GetFromJsonAsync<TargetDto>($"/api/targets/{h.TargetId}", RunHarness.Json, Ct);
        var cleared = await h.User.PutAsJsonAsync(url, new { resourceId = "" }, Ct);

        Assert.Equal(ResourceId, (await set.Content.ReadFromJsonAsync<TargetDto>(RunHarness.Json, Ct))!.AppInsightsResourceId);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Contains("resourceId", await invalid.Content.ReadAsStringAsync(Ct), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(HttpStatusCode.NotFound, byStranger.StatusCode);
        Assert.Equal(ResourceId, afterStranger!.AppInsightsResourceId);
        Assert.Null((await cleared.Content.ReadFromJsonAsync<TargetDto>(RunHarness.Json, Ct))!.AppInsightsResourceId);
    }

    [Fact]
    public async Task A_run_links_to_its_target_telemetry_for_its_window_plus_a_minute_each_side()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var agent = await h.RegisterAgentAsync();
        var run = await h.StartRunAsync();
        var queued = await TelemetryAsync(h.User, run.Id);
        Assert.Equal(run.Id, (await agent.NextJobAsync())!.RunId);
        (await agent.StartedAsync(run.Id)).EnsureSuccessStatusCode();
        var notConfigured = await TelemetryAsync(h.User, run.Id);
        (await h.User.PutAsJsonAsync($"/api/targets/{h.TargetId}/app-insights", new { resourceId = ResourceId }, Ct)).EnsureSuccessStatusCode();
        var whileRunning = await TelemetryAsync(h.User, run.Id);
        h.Clock.Advance(TimeSpan.FromSeconds(30));
        (await agent.FinishedAsync(run.Id, RunEndReason.Completed)).EnsureSuccessStatusCode();
        var ended = await TelemetryAsync(h.User, run.Id);
        var (stranger, _) = await h.Factory.LoginAsNewUserAsync();
        using var _stranger = stranger;
        var byStranger = await stranger.GetAsync($"/api/runs/{run.Id}/telemetry", Ct);
        var times = await h.WithDbAsync(db => db.Runs.IgnoreQueryFilters().Where(r => r.Id == run.Id).Select(r => new { r.StartedAt, r.EndedAt }).SingleAsync(Ct));

        Assert.Null(queued);            // never started: no traffic to look at
        Assert.Null(notConfigured);
        Assert.NotNull(whileRunning);   // a live run's window ends "now"
        var window = Decode(ended!).Timespan.Split('/');
        // The link carries milliseconds.
        Assert.Equal(times.StartedAt!.Value.AddMinutes(-1), DateTimeOffset.Parse(window[0], System.Globalization.CultureInfo.InvariantCulture), TimeSpan.FromMilliseconds(1));
        Assert.Equal(times.EndedAt!.Value.AddMinutes(1), DateTimeOffset.Parse(window[1], System.Globalization.CultureInfo.InvariantCulture), TimeSpan.FromMilliseconds(1));
        Assert.True(times.EndedAt - times.StartedAt >= TimeSpan.FromSeconds(30));
        Assert.Equal(HttpStatusCode.NotFound, byStranger.StatusCode);
    }

    private static async Task<string?> TelemetryAsync(HttpClient client, Guid runId) =>
        (await client.GetFromJsonAsync<TelemetryDto>($"/api/runs/{runId}/telemetry", RunHarness.Json, Ct))!.Url;

    private static Link Decode(string url)
    {
        var marker = "/initiator/AnalyticsShareLinkToQuery/isQueryEditorVisible/true/scope/";
        var at = url.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(at > 0, url);
        var parts = url[(at + marker.Length)..].Split('/');
        Assert.Equal(["query", "isQueryBase64Compressed", "true", "timespanInIsoFormat"], [parts[1], parts[3], parts[4], parts[5]]);
        Assert.Equal(7, parts.Length); // every value is escaped, so none adds a segment

        using var gzip = new GZipStream(new MemoryStream(Convert.FromBase64String(Uri.UnescapeDataString(parts[2]))), CompressionMode.Decompress);
        using var reader = new StreamReader(gzip, Encoding.UTF8);
        return new Link(url[..at], Uri.UnescapeDataString(parts[0]), reader.ReadToEnd(), Uri.UnescapeDataString(parts[6]));
    }

    private sealed record Link(string Prefix, string Scope, string Query, string Timespan);

    private sealed record TargetDto(Guid Id, string? AppInsightsResourceId);

    private sealed record TelemetryDto(string? Url);
}
