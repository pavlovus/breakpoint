using System.Text.Json;
using Breakpoint.Api.Data.Entities;
using Breakpoint.Contracts.Agents;
using Breakpoint.Engine.Metrics;

namespace Breakpoint.Api.Features.Agents;

/// <summary>
/// Turns an agent's batch into <see cref="RunSecond"/> rows: validates every number (an agent is trusted to
/// identify itself, not to send sane data), computes percentiles from the histograms itself, and adds the
/// whole-scenario row (step −1) per second by merging the step histograms (§10 step 3).
/// </summary>
public static class MetricsBatchReader
{
    /// <summary>Two minutes of a 10-step scenario per batch is far more than an agent sends (it chunks at 60 s).</summary>
    public const int MaxRowsPerBatch = 1_200;

    /// <summary>Seconds after the planned end that may still carry data (overrun allowance + last partial second).</summary>
    public const int SecondsAfterPlannedEnd = 180;

    /// <summary>Far above any cap (300 rps), low enough that sums can never overflow.</summary>
    public const int MaxRequestsPerRow = 100_000;

    public static IReadOnlyList<RunSecond>? Read(
        Guid runId, MetricsBatch batch, int stepCount, int plannedDurationSeconds, int maxVirtualUsers, out string? error)
    {
        ArgumentNullException.ThrowIfNull(batch);
        error = Validate(batch, stepCount, plannedDurationSeconds, maxVirtualUsers);
        if (error is not null)
        {
            return null;
        }

        var rows = new List<RunSecond>(batch.Seconds.Count + (batch.Seconds.Count / Math.Max(1, stepCount)) + 1);
        var stepHistogram = new LatencyHistogram();
        foreach (var second in batch.Seconds.GroupBy(s => s.Second).OrderBy(g => g.Key))
        {
            var total = new LatencyHistogram();
            var totalCodes = new Dictionary<int, int>();
            int requests = 0, successes = 0, httpErrors = 0, timeouts = 0, connectionErrors = 0, bodyTooLarge = 0, extractionErrors = 0, activeVirtualUsers = 0;

            foreach (var step in second.OrderBy(s => s.StepIndex))
            {
                try
                {
                    LatencyHistogram.DecodeInto(step.Histogram, stepHistogram);
                }
                catch (FormatException ex)
                {
                    error = $"Second {step.Second}, step {step.StepIndex}: {ex.Message}";
                    return null;
                }

                if (stepHistogram.TotalCount != step.Requests - step.ConnectionErrors)
                {
                    error = $"Second {step.Second}, step {step.StepIndex}: histogram holds {stepHistogram.TotalCount} values, expected {step.Requests - step.ConnectionErrors}.";
                    return null;
                }

                rows.Add(ToRow(runId, step.StepIndex, step, stepHistogram, step.StatusCodes));
                total.Add(stepHistogram);
                foreach (var (code, count) in step.StatusCodes)
                {
                    totalCodes[code] = totalCodes.GetValueOrDefault(code) + count;
                }

                requests += step.Requests;
                successes += step.Successes;
                httpErrors += step.HttpErrors;
                timeouts += step.Timeouts;
                connectionErrors += step.ConnectionErrors;
                bodyTooLarge += step.BodyTooLarge;
                extractionErrors += step.ExtractionErrors;
                activeVirtualUsers = Math.Max(activeVirtualUsers, step.ActiveVirtualUsers);
            }

            var all = new StepSecond
            {
                Second = second.Key,
                StepIndex = RunSecond.AllSteps,
                ActiveVirtualUsers = activeVirtualUsers,
                Requests = requests,
                Successes = successes,
                HttpErrors = httpErrors,
                Timeouts = timeouts,
                ConnectionErrors = connectionErrors,
                BodyTooLarge = bodyTooLarge,
                ExtractionErrors = extractionErrors,
            };
            rows.Add(ToRow(runId, RunSecond.AllSteps, all, total, totalCodes));
        }

        return rows;
    }

    private static string? Validate(MetricsBatch batch, int stepCount, int plannedDurationSeconds, int maxVirtualUsers)
    {
        if (batch.Sequence < 0 || batch.Seconds is null || batch.Seconds.Count > MaxRowsPerBatch)
        {
            return $"A batch needs a sequence ≥ 0 and at most {MaxRowsPerBatch} rows.";
        }

        var seen = new HashSet<(int, int)>();
        foreach (var row in batch.Seconds)
        {
            if (row is null || row.StatusCodes is null || row.Histogram is null)
            {
                return "A row is incomplete.";
            }

            if (row.Second < 0 || row.Second > plannedDurationSeconds + SecondsAfterPlannedEnd)
            {
                return $"Second {row.Second} is outside the run.";
            }

            if (row.StepIndex < 0 || row.StepIndex >= stepCount)
            {
                return $"Step {row.StepIndex} does not exist.";
            }

            if (!seen.Add((row.Second, row.StepIndex)))
            {
                return $"Second {row.Second}, step {row.StepIndex} appears twice.";
            }

            if (row.ActiveVirtualUsers < 0 || row.ActiveVirtualUsers > maxVirtualUsers)
            {
                return $"Second {row.Second}: {row.ActiveVirtualUsers} virtual users is outside the caps.";
            }

            if (row.Requests is < 0 or > MaxRequestsPerRow)
            {
                return $"Second {row.Second}, step {row.StepIndex}: request count is out of range.";
            }

            if (row.Successes < 0 || row.HttpErrors < 0 || row.Timeouts < 0 || row.ConnectionErrors < 0 || row.BodyTooLarge < 0 || row.ExtractionErrors < 0
                || (long)row.Successes + row.HttpErrors + row.Timeouts + row.ConnectionErrors + row.BodyTooLarge + row.ExtractionErrors != row.Requests)
            {
                return $"Second {row.Second}, step {row.StepIndex}: outcome counts don't add up to the request count.";
            }

            if (row.StatusCodes.Count > 100 || row.StatusCodes.Any(c => c.Key is < 0 or > 599 || c.Value < 0))
            {
                return $"Second {row.Second}, step {row.StepIndex}: invalid status codes.";
            }
        }

        // Every step of a second arrives together, so the whole-scenario row is complete.
        foreach (var second in batch.Seconds.GroupBy(s => s.Second))
        {
            if (second.Count() != stepCount)
            {
                return $"Second {second.Key} does not report every step.";
            }
        }

        return null;
    }

    private static RunSecond ToRow(Guid runId, int stepIndex, StepSecond source, LatencyHistogram histogram, IReadOnlyDictionary<int, int> codes) => new()
    {
        RunId = runId,
        StepIndex = stepIndex,
        Second = source.Second,
        ActiveVirtualUsers = source.ActiveVirtualUsers,
        Requests = source.Requests,
        Successes = source.Successes,
        HttpErrors = source.HttpErrors,
        Timeouts = source.Timeouts,
        ConnectionErrors = source.ConnectionErrors,
        BodyTooLarge = source.BodyTooLarge,
        ExtractionErrors = source.ExtractionErrors,
        // ≤ 60 s in µs always fits an int.
        P50Us = (int)histogram.ValueAtPercentile(50),
        P95Us = (int)histogram.ValueAtPercentile(95),
        P99Us = (int)histogram.ValueAtPercentile(99),
        MaxUs = (int)histogram.MaxValue,
        StatusCodes = JsonSerializer.Serialize(codes),
        Histogram = histogram.Encode(),
    };
}
