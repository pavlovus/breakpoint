using System.Text;
using System.Text.RegularExpressions;

namespace Breakpoint.Engine.Scenarios;

/// <summary>
/// A text of a step with <c>{{name}}</c> placeholders (F-16), parsed once and rendered per request. Anything that is
/// not exactly a name in double braces stays literal, so JSON with nested braces needs no escaping.
/// </summary>
public sealed partial class ValueTemplate
{
    /// <summary>Literal, variable, literal, ...: odd indexes are variable names.</summary>
    private readonly string[] _parts;

    private ValueTemplate(string[] parts) => _parts = parts;

    public bool HasVariables => _parts.Length > 1;

    /// <summary>The whole text when it has no placeholders, otherwise null.</summary>
    public string? Constant => HasVariables ? null : _parts[0];

    public IEnumerable<string> Variables => _parts.Where((_, i) => i % 2 == 1);

    // Split returns the captured names between the literals.
    public static ValueTemplate Parse(string? text) => new(Placeholder().Split(text ?? string.Empty));

    public static bool IsVariableName(string? name) => name is not null && VariableName().IsMatch(name);

    /// <summary>The text with every placeholder replaced by what <paramref name="valueOf"/> returns for its name.</summary>
    public string Render(Func<string, string> valueOf)
    {
        ArgumentNullException.ThrowIfNull(valueOf);
        var result = new StringBuilder();
        for (var i = 0; i < _parts.Length; i++)
        {
            result.Append(i % 2 == 0 ? _parts[i] : valueOf(_parts[i]));
        }

        return result.ToString();
    }

    [GeneratedRegex(@"\{\{\s*([A-Za-z_][A-Za-z0-9_]{0,49})\s*\}\}")]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"\A[A-Za-z_][A-Za-z0-9_]{0,49}\z")]
    private static partial Regex VariableName();
}
