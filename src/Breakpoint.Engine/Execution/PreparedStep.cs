using System.Net.Http.Headers;
using System.Text;
using Breakpoint.Contracts.Scenarios;

namespace Breakpoint.Engine.Execution;

/// <summary>
/// A scenario step turned into everything needed to build its request quickly and safely: the absolute
/// URI (checked to stay on the verified origin), the method, headers split into request and content
/// headers, and the UTF-8 body.
/// </summary>
internal sealed class PreparedStep
{
    /// <summary>Identifies the traffic in the target's logs, unless the scenario sets its own User-Agent.</summary>
    public const string DefaultUserAgent = "Breakpoint/1.0 (load test of a verified target)";

    private PreparedStep(
        HttpMethod method,
        Uri uri,
        KeyValuePair<string, string>[] requestHeaders,
        KeyValuePair<string, string>[] contentHeaders,
        byte[]? body,
        int? expectedStatus,
        TimeSpan thinkTime)
    {
        Method = method;
        Uri = uri;
        RequestHeaders = requestHeaders;
        ContentHeaders = contentHeaders;
        Body = body;
        ExpectedStatus = expectedStatus;
        ThinkTime = thinkTime;
    }

    public HttpMethod Method { get; }

    public Uri Uri { get; }

    public KeyValuePair<string, string>[] RequestHeaders { get; }

    public KeyValuePair<string, string>[] ContentHeaders { get; }

    public byte[]? Body { get; }

    public int? ExpectedStatus { get; }

    public TimeSpan ThinkTime { get; }

    public bool IsExpected(int statusCode) =>
        ExpectedStatus is { } expected ? statusCode == expected : statusCode is >= 200 and < 400;

    public HttpRequestMessage CreateRequest()
    {
        var request = new HttpRequestMessage(Method, Uri);
        foreach (var header in RequestHeaders)
        {
            request.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        if (Body is not null)
        {
            request.Content = new ByteArrayContent(Body);
            foreach (var header in ContentHeaders)
            {
                request.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
        }

        return request;
    }

    /// <summary>
    /// Fails if the step would leave <paramref name="origin"/>. The control plane validated the scenario
    /// already; this is the agent's own check (defense in depth, FR-06 AC7).
    /// </summary>
    public static PreparedStep Create(Uri origin, ScenarioStep step)
    {
        ArgumentNullException.ThrowIfNull(origin);
        ArgumentNullException.ThrowIfNull(step);

        var uri = new Uri(origin, step.Path);
        if (!step.Path.StartsWith('/') || Uri.Compare(uri, origin, UriComponents.SchemeAndServer, UriFormat.UriEscaped, StringComparison.OrdinalIgnoreCase) != 0)
        {
            throw new InvalidOperationException($"Step '{step.Name}' leaves the target origin.");
        }

        var requestHeaders = new List<KeyValuePair<string, string>>();
        var contentHeaders = new List<KeyValuePair<string, string>>();
        foreach (var header in step.Headers)
        {
            // HttpClient keeps Content-* headers on the content object, not on the request.
            var list = header.Name.StartsWith("Content-", StringComparison.OrdinalIgnoreCase) ? contentHeaders : requestHeaders;
            list.Add(new(header.Name, header.Value));
        }

        if (!requestHeaders.Exists(h => h.Key.Equals("User-Agent", StringComparison.OrdinalIgnoreCase)))
        {
            requestHeaders.Add(new("User-Agent", DefaultUserAgent));
        }

        byte[]? body = null;
        if (step.Body is not null)
        {
            body = Encoding.UTF8.GetBytes(step.Body);
            if (!contentHeaders.Exists(h => h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)))
            {
                var trimmed = step.Body.TrimStart();
                var mediaType = trimmed.StartsWith('{') || trimmed.StartsWith('[') ? "application/json" : "text/plain";
                contentHeaders.Add(new("Content-Type", new MediaTypeHeaderValue(mediaType, "utf-8").ToString()));
            }
        }

        return new PreparedStep(
            new HttpMethod(step.Method),
            uri,
            [.. requestHeaders],
            [.. contentHeaders],
            body,
            step.ExpectedStatus,
            TimeSpan.FromMilliseconds(step.ThinkTimeMs));
    }
}
