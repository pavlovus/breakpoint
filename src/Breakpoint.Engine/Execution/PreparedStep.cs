using System.Net.Http.Headers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Breakpoint.Contracts.Scenarios;
using Breakpoint.Engine.Scenarios;

namespace Breakpoint.Engine.Execution;

/// <summary>
/// A scenario step turned into everything needed to build its request quickly and safely: the absolute
/// URI (checked to stay on the verified origin), the method, headers split into request and content
/// headers, and the UTF-8 body. Parts with <c>{{name}}</c> placeholders (F-16) are filled in per request instead.
/// </summary>
internal sealed class PreparedStep
{
    /// <summary>Identifies the traffic in the target's logs, unless the scenario sets its own User-Agent.</summary>
    public const string DefaultUserAgent = "Breakpoint/1.0 (load test of a verified target)";

    /// <summary>
    /// Limits of a filled-in request. A scenario can't exceed them by itself, only with long extracted values, which
    /// would otherwise multiply the traffic per request.
    /// </summary>
    public const int MaxUrlLength = 16 * 1024;

    public const int MaxFilledBodyBytes = 256 * 1024;

    private readonly string _name;
    private readonly Uri _origin;
    private readonly HttpMethod _method;
    private readonly KeyValuePair<string, ValueTemplate>[] _requestHeaders;
    private readonly KeyValuePair<string, ValueTemplate>[] _contentHeaders;
    private readonly int? _expectedStatus;

    // Either the ready value (no placeholders, the usual case) or the template to fill in.
    private readonly Uri? _uri;
    private readonly ValueTemplate _path;
    private readonly byte[]? _body;
    private readonly ValueTemplate? _bodyTemplate;
    private readonly Func<string, string> _escapeInBody;

    private PreparedStep(Uri origin, ScenarioStep step)
    {
        _name = step.Name;
        _origin = origin;
        _method = new HttpMethod(step.Method);
        _expectedStatus = step.ExpectedStatus;
        ThinkTime = TimeSpan.FromMilliseconds(step.ThinkTimeMs);
        Values = ResponseValues.Create(step);

        _path = ValueTemplate.Parse(step.Path);
        if (_path.HasVariables)
        {
            // Fail before the run starts, not at the first request.
            OnOrigin(_path.Render(_ => "x"));
        }
        else
        {
            _uri = OnOrigin(step.Path);
        }

        // HttpClient keeps Content-* headers on the content object, not on the request.
        var headers = (step.Headers ?? []).ToLookup(h => h.Name.StartsWith("Content-", StringComparison.OrdinalIgnoreCase));
        var requestHeaders = headers[false].ToList();
        var contentHeaders = headers[true].ToList();
        if (!requestHeaders.Exists(h => h.Name.Equals("User-Agent", StringComparison.OrdinalIgnoreCase)))
        {
            requestHeaders.Add(new("User-Agent", DefaultUserAgent));
        }

        _escapeInBody = value => value;
        if (step.Body is not null)
        {
            var contentType = contentHeaders.Find(h => h.Name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))?.Value;
            if (contentType is null)
            {
                var trimmed = step.Body.TrimStart();
                var mediaType = trimmed.StartsWith('{') || trimmed.StartsWith('[') ? "application/json" : "text/plain";
                contentType = new MediaTypeHeaderValue(mediaType, "utf-8").ToString();
                contentHeaders.Add(new("Content-Type", contentType));
            }

            _escapeInBody = contentType.Contains("json", StringComparison.OrdinalIgnoreCase) ? EscapeInJson
                : contentType.Contains("x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase) ? Uri.EscapeDataString
                : _escapeInBody;
            var body = ValueTemplate.Parse(step.Body);
            _bodyTemplate = body.HasVariables ? body : null;
            _body = body.HasVariables ? null : Encoding.UTF8.GetBytes(step.Body);
        }

        _requestHeaders = [.. requestHeaders.Select(h => KeyValuePair.Create(h.Name, ValueTemplate.Parse(h.Value)))];
        _contentHeaders = [.. contentHeaders.Select(h => KeyValuePair.Create(h.Name, ValueTemplate.Parse(h.Value)))];
    }

    public TimeSpan ThinkTime { get; }

    /// <summary>What the step takes from its response; null when nothing.</summary>
    public ResponseValues? Values { get; }

    public bool IsExpected(int statusCode) => StatusExpectation.IsExpected(_expectedStatus, statusCode);

    /// <param name="values">Extracted by the earlier steps of this iteration.</param>
    /// <exception cref="InvalidOperationException">The filled-in request is too large or leaves the origin.</exception>
    public HttpRequestMessage CreateRequest(IReadOnlyDictionary<string, string> values)
    {
        var request = new HttpRequestMessage(_method, _uri ?? FillUri(values));
        foreach (var header in _requestHeaders)
        {
            request.Headers.TryAddWithoutValidation(header.Key, Fill(header.Value, values));
        }

        if ((_bodyTemplate is null ? _body : FillBody(_bodyTemplate, values)) is { } body)
        {
            request.Content = new ByteArrayContent(body);
            foreach (var header in _contentHeaders)
            {
                request.Content.Headers.TryAddWithoutValidation(header.Key, Fill(header.Value, values));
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

        return new PreparedStep(origin, step);
    }

    private Uri OnOrigin(string path)
    {
        if (path.Length > MaxUrlLength)
        {
            throw new InvalidOperationException($"The URL of step '{_name}' became longer than {MaxUrlLength / 1024} KB with its extracted values.");
        }

        var uri = new Uri(_origin, path);
        if (!path.StartsWith('/') || Uri.Compare(uri, _origin, UriComponents.SchemeAndServer, UriFormat.UriEscaped, StringComparison.OrdinalIgnoreCase) != 0)
        {
            throw new InvalidOperationException($"Step '{_name}' leaves the target origin.");
        }

        return uri;
    }

    // Separate methods: a lambda in CreateRequest would allocate for every request, also without placeholders.
    // The origin is checked on the final URL too: its values came from a response.
    private Uri FillUri(IReadOnlyDictionary<string, string> values) => OnOrigin(_path.Render(name => Uri.EscapeDataString(values[name])));

    private static string Fill(ValueTemplate header, IReadOnlyDictionary<string, string> values) =>
        header.Constant ?? FillHeader(header, values);

    private static string FillHeader(ValueTemplate header, IReadOnlyDictionary<string, string> values) => header.Render(name => values[name]);

    private byte[] FillBody(ValueTemplate template, IReadOnlyDictionary<string, string> values)
    {
        var body = Encoding.UTF8.GetBytes(template.Render(name => _escapeInBody(values[name])));
        return body.Length <= MaxFilledBodyBytes
            ? body
            : throw new InvalidOperationException($"The body of step '{_name}' became larger than {MaxFilledBodyBytes / 1024} KB with its extracted values.");
    }

    private static string EscapeInJson(string value) => JsonEncodedText.Encode(value, JavaScriptEncoder.UnsafeRelaxedJsonEscaping).ToString();
}
