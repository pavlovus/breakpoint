namespace Breakpoint.Api.Features.Runs;

/// <summary>
/// "There may be work" without asking the database (ADR-034). <see cref="Notify"/> raises it; a checker reads
/// <see cref="Version"/>, looks in the database, and if it found nothing calls <see cref="MarkEmpty"/> with
/// that version: a notification that arrived meanwhile bumped the version, so it is never lost.
/// Starts raised, so the first check after a restart looks at the database once.
/// </summary>
public sealed class WorkSignal
{
    private readonly Lock _gate = new();
    private long _version = 1;
    private long _emptyAtVersion;
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public long Version
    {
        get
        {
            lock (_gate)
            {
                return _version;
            }
        }
    }

    public bool MayHaveWork
    {
        get
        {
            lock (_gate)
            {
                return _emptyAtVersion != _version;
            }
        }
    }

    public void Notify()
    {
        TaskCompletionSource changed;
        lock (_gate)
        {
            _version++;
            changed = _changed;
            _changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        changed.TrySetResult();
    }

    public void MarkEmpty(long observedVersion)
    {
        lock (_gate)
        {
            if (_version == observedVersion)
            {
                _emptyAtVersion = observedVersion;
            }
        }
    }

    /// <summary>Completes when there may be work (at once if already so) or after <paramref name="timeout"/>.</summary>
    public async Task WaitAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        Task changed;
        lock (_gate)
        {
            if (_emptyAtVersion != _version)
            {
                return;
            }

            changed = _changed.Task;
        }

        try
        {
            await changed.WaitAsync(timeout, cancellationToken);
        }
        catch (TimeoutException)
        {
            // Nothing happened: the caller decides what to do next.
        }
    }
}

/// <summary>The two signals of the run lifecycle, one instance per process (single App Service instance).</summary>
public sealed class RunSignals
{
    /// <summary>A run may be waiting in the queue (agents' long poll).</summary>
    public WorkSignal Queue { get; } = new();

    /// <summary>A run may be non-terminal (watchdog).</summary>
    public WorkSignal Active { get; } = new();

    public void RunQueued()
    {
        Queue.Notify();
        Active.Notify();
    }
}
