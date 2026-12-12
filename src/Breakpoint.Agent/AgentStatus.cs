using System.Diagnostics;
using System.Reflection;

namespace Breakpoint.Agent;

public static class AgentVersion
{
    public static string Current { get; } =
        typeof(AgentVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
}

/// <summary>
/// What the agent is doing right now: reported in heartbeats and written to the state file that
/// <c>deploy.sh</c> checks before restarting the service (§14.3).
/// </summary>
public sealed class AgentStatus(AgentOptions options)
{
    private readonly Lock _gate = new();
    private Guid? _currentRunId;

    public Guid? CurrentRunId
    {
        get
        {
            lock (_gate)
            {
                return _currentRunId;
            }
        }
    }

    public void SetRunning(Guid runId) => Set(runId);

    public void SetIdle() => Set(null);

    private void Set(Guid? runId)
    {
        lock (_gate)
        {
            _currentRunId = runId;
            if (options.StateFilePath is not { Length: > 0 } path)
            {
                return;
            }

            // Write-then-rename, so deploy.sh never reads a half-written file.
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, runId is { } id ? $"running {id}\n" : "idle\n");
            File.Move(temporary, path, overwrite: true);
        }
    }
}

/// <summary>Process CPU usage in % of the whole machine (all cores = 100 %) since the previous sample.</summary>
public sealed class CpuSampler
{
    private readonly Process _process = Process.GetCurrentProcess();
    private TimeSpan _lastCpu;
    private long _lastTimestamp;

    public CpuSampler()
    {
        _lastCpu = _process.TotalProcessorTime;
        _lastTimestamp = Stopwatch.GetTimestamp();
    }

    public double Sample()
    {
        _process.Refresh();
        var cpu = _process.TotalProcessorTime;
        var now = Stopwatch.GetTimestamp();
        var wall = Stopwatch.GetElapsedTime(_lastTimestamp, now);
        var percent = wall <= TimeSpan.Zero ? 0 : (cpu - _lastCpu) / wall / Environment.ProcessorCount * 100;
        _lastCpu = cpu;
        _lastTimestamp = now;
        return Math.Clamp(percent, 0, 100);
    }

    public static long WorkingSetMegabytes()
    {
        using var process = Process.GetCurrentProcess();
        return process.WorkingSet64 / (1024 * 1024);
    }
}

/// <summary>§9.4: CPU above 85 % for 5 consecutive one-second samples marks the run's numbers unreliable.</summary>
public sealed class SaturationDetector
{
    public const double ThresholdPercent = 85;
    public const int ConsecutiveSamples = 5;
    private int _streak;

    public bool Saturated { get; private set; }

    public void Add(double cpuPercent)
    {
        _streak = cpuPercent > ThresholdPercent ? _streak + 1 : 0;
        if (_streak >= ConsecutiveSamples)
        {
            Saturated = true;
        }
    }
}
