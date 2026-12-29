using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;

namespace Breakpoint.Engine.Scenarios;

/// <summary>
/// The path of one value in a JSON answer (F-16): property names separated by dots and array positions in brackets,
/// e.g. <c>data.items[0].id</c>. A leading <c>$.</c> is accepted, because that is how JSONPath users write it.
/// No wildcards or filters on purpose (ADR-050).
/// </summary>
public sealed class JsonValuePath
{
    public const int MaxLength = 200;

    /// <summary>Property name, or null for an array position.</summary>
    private readonly (string? Name, int Index)[] _segments;

    private JsonValuePath((string? Name, int Index)[] segments) => _segments = segments;

    public static bool TryParse(string? text, [NotNullWhen(true)] out JsonValuePath? path)
    {
        path = null;
        if (string.IsNullOrEmpty(text) || text.Length > MaxLength)
        {
            return false;
        }

        var rest = text.AsSpan();
        if (rest.StartsWith("$.") || rest.StartsWith("$["))
        {
            rest = rest[(rest[1] == '.' ? 2 : 1)..];
        }

        var segments = new List<(string?, int)>();
        var nameExpected = rest is not ['[', ..];
        while (nameExpected || !rest.IsEmpty)
        {
            if (nameExpected)
            {
                var end = rest.IndexOfAny('.', '[', ']');
                var name = end < 0 ? rest : rest[..end];
                if (name.IsWhiteSpace())
                {
                    return false;
                }

                segments.Add((name.ToString(), 0));
                rest = rest[name.Length..];
                nameExpected = false;
            }
            else if (rest[0] == '.')
            {
                rest = rest[1..];
                nameExpected = true;
            }
            else if (rest[0] == '[' && rest.IndexOf(']') is var close and > 1
                && int.TryParse(rest[1..close], NumberStyles.None, CultureInfo.InvariantCulture, out var index))
            {
                segments.Add((null, index));
                rest = rest[(close + 1)..];
            }
            else
            {
                return false;
            }
        }

        path = new JsonValuePath([.. segments]);
        return true;
    }

    /// <summary>The string, number or boolean at the path; false when there is none (missing, null, object, array).</summary>
    public bool TryRead(JsonElement root, [NotNullWhen(true)] out string? value)
    {
        value = null;
        var current = root;
        foreach (var (name, index) in _segments)
        {
            if (name is null)
            {
                if (current.ValueKind != JsonValueKind.Array || index >= current.GetArrayLength())
                {
                    return false;
                }

                current = current[index];
            }
            else if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(name, out current))
            {
                return false;
            }
        }

        value = current.ValueKind switch
        {
            JsonValueKind.String => current.GetString(),
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => current.GetRawText(),
            _ => null,
        };
        return value is not null;
    }
}
