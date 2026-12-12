using System.Collections.Concurrent;
using Breakpoint.Contracts.Agents;
using Breakpoint.Engine.Execution;
using Breakpoint.Engine.Metrics;

namespace Breakpoint.Agent.Tests.Infrastructure;

/// <summary>Keeps every published second, with helpers that total them like the control plane will.</summary>
public sealed class CollectingSink : IMetricsSink
{
    public ConcurrentQueue<IReadOnlyList<StepSecond>> Seconds { get; } = new();

    public IEnumerable<StepSecond> Rows => Seconds.SelectMany(s => s);

    public void Publish(IReadOnlyList<StepSecond> second) => Seconds.Enqueue(second);

    public int Sum(Func<StepSecond, int> selector) => Rows.Sum(selector);

    public LatencyHistogram MergedHistogram()
    {
        var merged = new LatencyHistogram();
        foreach (var row in Rows)
        {
            merged.Add(LatencyHistogram.Decode(row.Histogram));
        }

        return merged;
    }
}
