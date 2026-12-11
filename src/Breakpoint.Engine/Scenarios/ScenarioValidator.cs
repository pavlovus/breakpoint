using System.Text;
using System.Text.RegularExpressions;
using Breakpoint.Contracts;
using Breakpoint.Contracts.Scenarios;

namespace Breakpoint.Engine.Scenarios;

/// <summary>
/// FR-04 AC2 rules. Pure function, used by the control plane on save and before each run (the agent
/// re-checks the caps). Error keys are camelCase JSON paths (<c>steps[0].path</c>) so the SPA can
/// put each message next to its field.
/// </summary>
public static partial class ScenarioValidator
{
    public const int MaxSteps = 10;
    public const int MaxStages = 10;
    public const int MaxHeaders = 10;
    public const int MaxBodyBytes = 16 * 1024;
    public const int MaxPathLength = 2000;
    public const int MaxThinkTimeMs = 10_000;
    public const int MaxRequestTimeoutSeconds = 30;

    public static readonly IReadOnlySet<string> Methods = new HashSet<string>(StringComparer.Ordinal) { "GET", "POST", "PUT", "PATCH", "DELETE" };

    /// <summary>
    /// Set by the HTTP stack itself or hop-by-hop: letting a user set them would allow request
    /// smuggling tricks or a different virtual host than the verified origin.
    /// </summary>
    public static readonly IReadOnlySet<string> ForbiddenHeaders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Host", "Content-Length", "Connection", "Transfer-Encoding", "Keep-Alive", "Upgrade", "TE", "Trailer",
        "Proxy-Connection", "Expect",
    };

    private static readonly Uri ProbeOrigin = new("https://origin.invalid");

    public static IReadOnlyDictionary<string, string[]> Validate(ScenarioDefinition? definition, SafetyLimits limits)
    {
        ArgumentNullException.ThrowIfNull(limits);
        var errors = new Dictionary<string, List<string>>();
        void Add(string key, string message)
        {
            if (!errors.TryGetValue(key, out var list))
            {
                errors[key] = list = [];
            }

            list.Add(message);
        }

        if (definition is null)
        {
            Add("", "A scenario definition is required.");
            return Freeze(errors);
        }

        ValidateSteps(definition.Steps, Add);
        ValidateStages(definition.Stages, limits, Add);

        if (definition.RequestTimeoutSeconds is < 1 or > MaxRequestTimeoutSeconds)
        {
            Add("requestTimeoutSeconds", $"Request timeout must be between 1 and {MaxRequestTimeoutSeconds} seconds.");
        }

        if (definition.Thresholds is { } thresholds)
        {
            ValidateLatency(thresholds.P95LatencyMs, "thresholds.p95LatencyMs", Add);
            ValidateLatency(thresholds.P99LatencyMs, "thresholds.p99LatencyMs", Add);
            if (thresholds.MaxErrorRatePercent is < 0 or > 100)
            {
                Add("thresholds.maxErrorRatePercent", "Error rate threshold must be between 0 and 100 %.");
            }
        }

        return Freeze(errors);
    }

    private static void ValidateSteps(IReadOnlyList<ScenarioStep>? steps, Action<string, string> add)
    {
        if (steps is null || steps.Count is 0 or > MaxSteps)
        {
            add("steps", $"A scenario needs 1 to {MaxSteps} steps.");
            return;
        }

        for (var i = 0; i < steps.Count; i++)
        {
            var key = $"steps[{i}]";
            var step = steps[i];
            if (step is null)
            {
                add(key, "Step is empty.");
                continue;
            }

            if (string.IsNullOrWhiteSpace(step.Name) || step.Name.Length > 100)
            {
                add($"{key}.name", "Name is required (max 100 characters).");
            }

            if (step.Method is null || !Methods.Contains(step.Method))
            {
                add($"{key}.method", "Method must be GET, POST, PUT, PATCH or DELETE.");
            }

            if (PathError(step.Path) is { } pathError)
            {
                add($"{key}.path", pathError);
            }

            ValidateHeaders(step.Headers, key, add);

            if (step.Body is not null && Encoding.UTF8.GetByteCount(step.Body) > MaxBodyBytes)
            {
                add($"{key}.body", $"Body must be at most {MaxBodyBytes / 1024} KB.");
            }

            if (step.ExpectedStatus is < 100 or > 599)
            {
                add($"{key}.expectedStatus", "Expected status must be between 100 and 599.");
            }

            if (step.ThinkTimeMs is < 0 or > MaxThinkTimeMs)
            {
                add($"{key}.thinkTimeMs", $"Think time must be between 0 and {MaxThinkTimeMs} ms.");
            }
        }
    }

    /// <summary>The path must stay on the verified origin: no absolute URLs, no <c>//host</c>, no backslashes.</summary>
    private static string? PathError(string? path)
    {
        if (string.IsNullOrEmpty(path) || path[0] != '/')
        {
            return "Path must start with /.";
        }

        if (path.Length > MaxPathLength)
        {
            return $"Path must be at most {MaxPathLength} characters.";
        }

        // "//evil.example" is a scheme-relative URL; some parsers treat "\" like "/".
        if (path.StartsWith("//", StringComparison.Ordinal) || path.Contains('\\', StringComparison.Ordinal))
        {
            return "Path cannot change the origin (no //host, no backslashes).";
        }

        if (path.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)) || path.Contains('#', StringComparison.Ordinal))
        {
            return "Path must not contain spaces, control characters or a #fragment (use %20 for spaces).";
        }

        // Final word from the same parser HttpClient uses: combined with an origin, the host must not change.
        if (!Uri.TryCreate(ProbeOrigin, path, out var combined) || combined.Host != ProbeOrigin.Host || combined.Port != ProbeOrigin.Port)
        {
            return "Path cannot change the origin.";
        }

        return null;
    }

    private static void ValidateHeaders(IReadOnlyList<StepHeader>? headers, string stepKey, Action<string, string> add)
    {
        if (headers is null)
        {
            return;
        }

        if (headers.Count > MaxHeaders)
        {
            add($"{stepKey}.headers", $"At most {MaxHeaders} headers per step.");
            return;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var h = 0; h < headers.Count; h++)
        {
            var key = $"{stepKey}.headers[{h}]";
            var header = headers[h];
            if (header is null || string.IsNullOrEmpty(header.Name) || !HeaderName().IsMatch(header.Name))
            {
                add($"{key}.name", "Header name must be a valid HTTP token (letters, digits, - and a few symbols).");
                continue;
            }

            if (ForbiddenHeaders.Contains(header.Name))
            {
                add($"{key}.name", $"{header.Name} is set by Breakpoint and cannot be overridden.");
            }

            if (!seen.Add(header.Name))
            {
                add($"{key}.name", $"{header.Name} appears more than once.");
            }

            // CR/LF in a value would let it inject extra headers.
            if (header.Value is null || header.Value.Length > 4096 || header.Value.Any(c => c is '\r' or '\n' or '\0'))
            {
                add($"{key}.value", "Header value must be at most 4096 characters, without line breaks.");
            }
        }
    }

    private static void ValidateStages(IReadOnlyList<LoadStage>? stages, SafetyLimits limits, Action<string, string> add)
    {
        if (stages is null || stages.Count is 0 or > MaxStages)
        {
            add("stages", $"A load profile needs 1 to {MaxStages} stages.");
            return;
        }

        var total = 0;
        var peak = 0;
        for (var i = 0; i < stages.Count; i++)
        {
            var stage = stages[i];
            if (stage is null)
            {
                add($"stages[{i}]", "Stage is empty.");
                continue;
            }

            if (stage.DurationSeconds < 1)
            {
                add($"stages[{i}].durationSeconds", "Duration must be at least 1 second.");
            }

            if (stage.TargetVirtualUsers < 0 || stage.TargetVirtualUsers > limits.MaxVirtualUsers)
            {
                add($"stages[{i}].targetVirtualUsers", $"Virtual users must be between 0 and {limits.MaxVirtualUsers}.");
            }

            total += Math.Max(stage.DurationSeconds, 0);
            peak = Math.Max(peak, stage.TargetVirtualUsers);
        }

        if (total > limits.MaxDurationSeconds)
        {
            add("stages", $"Total duration is {total} s; the maximum is {limits.MaxDurationSeconds} s.");
        }

        if (peak < 1)
        {
            add("stages", "At least one stage must have 1 or more virtual users.");
        }
    }

    private static void ValidateLatency(double? value, string key, Action<string, string> add)
    {
        if (value is <= 0 or > 60_000 || (value is { } v && !double.IsFinite(v)))
        {
            add(key, "Latency threshold must be between 0 and 60 000 ms.");
        }
    }

    private static IReadOnlyDictionary<string, string[]> Freeze(Dictionary<string, List<string>> errors) =>
        errors.ToDictionary(e => e.Key, e => e.Value.ToArray());

    [GeneratedRegex(@"^[!#$%&'*+\-.^_`|~0-9A-Za-z]+$")]
    private static partial Regex HeaderName();
}
