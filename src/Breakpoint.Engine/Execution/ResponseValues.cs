using System.Net.Http.Headers;
using System.Text.Json;
using Breakpoint.Contracts.Scenarios;
using Breakpoint.Engine.Scenarios;

namespace Breakpoint.Engine.Execution;

/// <summary>
/// The extractions of one step (F-16), parsed once per run. Everything it reads comes from the target, so a value is
/// only accepted when it is short and has no control characters; where it goes, <see cref="PreparedStep"/> escapes it.
/// </summary>
internal sealed class ResponseValues
{
    public const int MaxValueLength = 4096;

    private readonly (string Name, JsonValuePath Path)[] _fromBody;
    private readonly (string Name, string Header)[] _fromHeaders;

    private ResponseValues((string, JsonValuePath)[] fromBody, (string, string)[] fromHeaders)
    {
        _fromBody = fromBody;
        _fromHeaders = fromHeaders;
    }

    /// <summary>The body has to be kept, not only drained.</summary>
    public bool NeedsBody => _fromBody.Length > 0;

    /// <summary>Null when the step extracts nothing.</summary>
    public static ResponseValues? Create(ScenarioStep step)
    {
        if (step.Extract is not { Count: > 0 } extract)
        {
            return null;
        }

        var fromBody = new List<(string, JsonValuePath)>();
        var fromHeaders = new List<(string, string)>();
        foreach (var item in extract)
        {
            if (item.Source == ExtractionSource.Header)
            {
                fromHeaders.Add((item.Name, item.Expression));
            }
            else if (JsonValuePath.TryParse(item.Expression, out var path))
            {
                fromBody.Add((item.Name, path));
            }
            else
            {
                throw new InvalidOperationException($"Step '{step.Name}' has an invalid JSON path for '{item.Name}'.");
            }
        }

        return new ResponseValues([.. fromBody], [.. fromHeaders]);
    }

    /// <summary>Puts every value into <paramref name="values"/>; false when at least one is missing or not usable.</summary>
    public bool TryRead(HttpResponseMessage response, ReadOnlyMemory<byte> body, Dictionary<string, string> values)
    {
        foreach (var (name, header) in _fromHeaders)
        {
            if (!TryAdd(values, name, FirstValue(response.Headers, header) ?? FirstValue(response.Content.Headers, header)))
            {
                return false;
            }
        }

        if (!NeedsBody)
        {
            return true;
        }

        // Some servers send a byte order mark, which the JSON reader does not accept.
        if (body.Span.StartsWith("\uFEFF"u8))
        {
            body = body[3..];
        }

        try
        {
            using var json = JsonDocument.Parse(body);
            foreach (var (name, path) in _fromBody)
            {
                if (!path.TryRead(json.RootElement, out var value) || !TryAdd(values, name, value))
                {
                    return false;
                }
            }

            return true;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            // Not JSON, or a string that is not valid text (a lone surrogate).
            return false;
        }
    }

    private static string? FirstValue(HttpHeaders headers, string name) =>
        headers.NonValidated.TryGetValues(name, out var found) ? found.FirstOrDefault() : null;

    private static bool TryAdd(Dictionary<string, string> values, string name, string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > MaxValueLength || value.Any(char.IsControl))
        {
            return false;
        }

        values[name] = value;
        return true;
    }
}
