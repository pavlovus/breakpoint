using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Breakpoint.Contracts.Agents;

namespace Breakpoint.Agent;

/// <summary>
/// The agent's only connection to the outside world besides load traffic: HTTPS calls to the control plane
/// (pull model, ADR-020). The authorization header is set once on the <see cref="HttpClient"/>.
/// </summary>
public sealed class ControlPlaneClient(HttpClient http)
{
    /// <summary>The server holds <c>jobs/next</c> open up to 20 s; the client waits a bit longer.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(40);

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    public static void Configure(HttpClient http, AgentOptions options)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(options);
        http.BaseAddress = options.ControlPlaneUrl;
        http.Timeout = Timeout;
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(AgentAuth.Scheme, options.AuthorizationParameter);
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"breakpoint-agent/{AgentVersion.Current}");
    }

    /// <summary>Null when there is no work (204 after the long poll).</summary>
    public async Task<AgentJob?> NextJobAsync(CancellationToken cancellationToken)
    {
        using var response = await http.PostAsync("api/agent/jobs/next", content: null, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return response.StatusCode == HttpStatusCode.NoContent
            ? null
            : await response.Content.ReadFromJsonAsync<AgentJob>(Json, cancellationToken);
    }

    public async Task HeartbeatAsync(HeartbeatRequest heartbeat, CancellationToken cancellationToken)
    {
        using var response = await http.PostAsJsonAsync("api/agent/heartbeat", heartbeat, Json, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    /// <summary>Acknowledges the assignment; false = do not start (cancelled meanwhile).</summary>
    public async Task<bool> StartedAsync(Guid runId, CancellationToken cancellationToken)
    {
        using var response = await http.PostAsync($"api/agent/runs/{runId}/started", content: null, cancellationToken);
        return await ReadContinueAsync(response, cancellationToken);
    }

    /// <summary>Posts a batch gzip-compressed (§10 step 1); false = stop the run now.</summary>
    public async Task<bool> PostMetricsAsync(Guid runId, MetricsBatch batch, CancellationToken cancellationToken)
    {
        using var body = new MemoryStream();
        await using (var gzip = new GZipStream(body, CompressionLevel.Fastest, leaveOpen: true))
        {
            await JsonSerializer.SerializeAsync(gzip, batch, Json, cancellationToken);
        }

        using var content = new ByteArrayContent(body.ToArray());
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        content.Headers.ContentEncoding.Add("gzip");
        using var response = await http.PostAsync($"api/agent/runs/{runId}/metrics", content, cancellationToken);
        return await ReadContinueAsync(response, cancellationToken);
    }

    public async Task FinishedAsync(Guid runId, RunFinishedRequest finished, CancellationToken cancellationToken)
    {
        using var response = await http.PostAsJsonAsync($"api/agent/runs/{runId}/finished", finished, Json, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    private static async Task<bool> ReadContinueAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        await EnsureSuccessAsync(response, cancellationToken);
        var answer = await response.Content.ReadFromJsonAsync<ContinueResponse>(Json, cancellationToken);
        return answer?.Continue ?? false;
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        // The problem title helps in journalctl; the body is small and never contains secrets.
        var detail = await response.Content.ReadAsStringAsync(cancellationToken);
        throw new HttpRequestException(
            $"Control plane answered {(int)response.StatusCode}: {Truncate(detail, 300)}", inner: null, response.StatusCode);
    }

    private static string Truncate(string value, int length) => value.Length <= length ? value : value[..length];

    /// <summary>
    /// 4xx means retrying the same request cannot help (agent disabled → 401, run not ours → 404, bad batch → 400);
    /// 5xx, 429 and network errors are worth retrying.
    /// </summary>
    public static bool IsPermanent(Exception exception) =>
        exception is HttpRequestException { StatusCode: { } status }
        && (int)status is >= 400 and < 500
        && status != HttpStatusCode.TooManyRequests
        && status != HttpStatusCode.RequestTimeout;
}
