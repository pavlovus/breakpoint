namespace Breakpoint.Api.Data.Entities;

/// <summary>
/// One step (or, with <see cref="AllSteps"/>, the whole scenario) during one second of a run (§7.1, ADR-022).
/// Latencies in microseconds, computed by the server from <see cref="Histogram"/>.
/// </summary>
public sealed class RunSecond
{
    public const int AllSteps = -1;

    public required Guid RunId { get; init; }

    public Run Run { get; init; } = null!;

    public required int StepIndex { get; init; }

    public required int Second { get; init; }

    public int ActiveVirtualUsers { get; init; }

    public int Requests { get; init; }

    public int Successes { get; init; }

    public int HttpErrors { get; init; }

    public int Timeouts { get; init; }

    public int ConnectionErrors { get; init; }

    public int BodyTooLarge { get; init; }

    /// <summary>Counted as errors: a value a later step needs was not in the response (F-16).</summary>
    public int ExtractionErrors { get; init; }

    public int P50Us { get; init; }

    public int P95Us { get; init; }

    public int P99Us { get; init; }

    public int MaxUs { get; init; }

    /// <summary>JSON object status code → count.</summary>
    public required string StatusCodes { get; init; }

    /// <summary>Encoded LatencyHistogram; merged for any window (never average percentiles). Empty once purged (ADR-047).</summary>
    public required byte[] Histogram { get; init; }
}
