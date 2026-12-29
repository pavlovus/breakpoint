using System.Text.Json.Serialization;

namespace Breakpoint.Contracts.Scenarios;

/// <summary>
/// What a run executes (FR-04 AC1). Stored as JSON on the scenario and copied unchanged into each
/// run as its immutable snapshot (ADR-006), then sent to the agent.
/// </summary>
public sealed record ScenarioDefinition
{
    /// <summary>1–10 requests a virtual user sends in order, then starts over.</summary>
    public IReadOnlyList<ScenarioStep> Steps { get; init; } = [];

    /// <summary>1–10 stages; each ramps linearly from the previous level (0 at start) to its target.</summary>
    public IReadOnlyList<LoadStage> Stages { get; init; } = [];

    public int RequestTimeoutSeconds { get; init; } = 10;

    public ScenarioThresholds? Thresholds { get; init; }

    [JsonIgnore]
    public int TotalDurationSeconds => Stages?.Sum(s => s?.DurationSeconds ?? 0) ?? 0;

    [JsonIgnore]
    public int PeakVirtualUsers => Stages is { Count: > 0 } ? Stages.Max(s => s?.TargetVirtualUsers ?? 0) : 0;
}

public sealed record ScenarioStep
{
    public string Name { get; init; } = string.Empty;

    /// <summary>GET, POST, PUT, PATCH or DELETE.</summary>
    public string Method { get; init; } = "GET";

    /// <summary>Path and query relative to the target's origin, e.g. <c>/api/products?page=2</c>.</summary>
    public string Path { get; init; } = "/";

    public IReadOnlyList<StepHeader> Headers { get; init; } = [];

    public string? Body { get; init; }

    /// <summary>Null means any 2xx or 3xx counts as success.</summary>
    public int? ExpectedStatus { get; init; }

    public int ThinkTimeMs { get; init; }

    /// <summary>Values taken from the response, for <c>{{name}}</c> in later steps (F-16, ADR-050).</summary>
    public IReadOnlyList<StepExtraction> Extract { get; init; } = [];
}

/// <summary>
/// One value a step takes from its response. <see cref="Expression"/> is a JSON path like <c>data.items[0].id</c>, or
/// a header name.
/// </summary>
public sealed record StepExtraction(string Name, ExtractionSource Source, string Expression);

/// <summary>By name everywhere, also in the stored JSON, whose serializer has no enum converter.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ExtractionSource>))]
public enum ExtractionSource
{
    JsonBody,
    Header,
}

/// <summary>
/// One request header. A secret one (F-18, ADR-046) has a different <see cref="Value"/> depending on where it is:
/// ciphertext in the database, empty in API answers, plain only on its way in and in the agent's job.
/// <see cref="SecretId"/> names a stored secret, so a save can keep it without knowing it.
/// </summary>
public sealed record StepHeader(
    string Name,
    string Value,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool IsSecret = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? SecretId = null)
{
    /// <summary>The generated one would print the value into whatever log or message formats the record.</summary>
    public override string ToString() => $"{Name}: {(IsSecret ? "[secret]" : Value)}";
}

public sealed record LoadStage(int DurationSeconds, int TargetVirtualUsers);

/// <summary>Pass/fail criteria of a run (FR-04 AC1). Absent values are not checked.</summary>
public sealed record ScenarioThresholds
{
    public double? P95LatencyMs { get; init; }

    public double? P99LatencyMs { get; init; }

    public double? MaxErrorRatePercent { get; init; }
}
