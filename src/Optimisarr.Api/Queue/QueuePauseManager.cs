using Optimisarr.Api.Library;

namespace Optimisarr.Api.Queue;

public interface IQueuePauseStateStore
{
    Task<bool> GetPausedAsync(CancellationToken cancellationToken);

    Task SetPausedAsync(bool paused, CancellationToken cancellationToken);
}

/// <summary>Resolves the scoped settings store without making the singleton pause manager scoped.</summary>
public sealed class QueuePauseStateStore(IServiceScopeFactory scopeFactory) : IQueuePauseStateStore
{
    public async Task<bool> GetPausedAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var settings = scope.ServiceProvider.GetRequiredService<SettingsStore>();
        return await settings.GetQueuePausedAsync(cancellationToken);
    }

    public async Task SetPausedAsync(bool paused, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var settings = scope.ServiceProvider.GetRequiredService<SettingsStore>();
        await settings.SetQueuePausedAsync(paused, cancellationToken);
    }
}

public sealed record AutomaticPauseGuardResult<T>(bool Started, T? Value) where T : class;

/// <summary>
/// Serializes durable pause transitions with automatic work (replacements, worker claims). A
/// completed pause request therefore means no automatic action is still in flight or can start
/// until Resume succeeds.
/// </summary>
/// <remarks>
/// Automatic actions no longer exclude one another, only pause transitions. A replacement
/// hashes multi-gigabyte files on the array for minutes; while it held the one lock, every worker's
/// claim waited behind it past the worker's 30-second request timeout, and paired workers sat idle
/// beside a full queue. Replacements still run one at a time among themselves
/// (<see cref="TryRunSerialAutomaticActionAsync{T}"/>).
/// </remarks>
public sealed class QueuePauseManager(
    QueuePauseControl control,
    IQueuePauseStateStore stateStore,
    ILogger<QueuePauseManager> logger)
{
    private readonly SemaphoreSlim _transition = new(1, 1);
    private readonly SemaphoreSlim _serial = new(1, 1);
    private readonly object _flight = new();
    private int _inFlight;
    private TaskCompletionSource _idle = Idle();

    private static TaskCompletionSource Idle()
    {
        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        idle.SetResult();
        return idle;
    }

    // Entered only while holding _transition, so a pause transition (which drains while holding it)
    // never misses an action that is about to start.
    private void EnterAction()
    {
        lock (_flight)
        {
            if (_inFlight++ == 0)
                _idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    private void ExitAction()
    {
        TaskCompletionSource? drained = null;
        lock (_flight)
        {
            if (--_inFlight == 0) drained = _idle;
        }
        drained?.TrySetResult();
    }

    private Task DrainActionsAsync(CancellationToken cancellationToken)
    {
        Task idle;
        lock (_flight) idle = _idle.Task;
        return idle.WaitAsync(cancellationToken);
    }

    public bool IsPaused => control.IsPaused;

    public QueuePauseSnapshot Snapshot => control.Snapshot;

    public void OnEncodeStarted(int pid) => control.OnEncodeStarted(pid);

    public async Task RestoreAsync(CancellationToken cancellationToken)
    {
        await _transition.WaitAsync(cancellationToken);
        try
        {
            await DrainActionsAsync(cancellationToken);
            if (await stateStore.GetPausedAsync(cancellationToken))
            {
                control.Pause();
                logger.LogInformation("Queue remains paused from the previous session (manual pause).");
            }
        }
        finally
        {
            _transition.Release();
        }
    }

    public async Task PauseAsync(CancellationToken cancellationToken)
    {
        await _transition.WaitAsync(cancellationToken);
        try
        {
            // No new automatic action can start while this holds _transition; wait for the ones
            // already running, as the single lock used to. Nothing has changed yet, so the wait
            // may still be cancelled.
            await DrainActionsAsync(cancellationToken);
            // Once the transition starts it must finish even if the HTTP client disconnects. Persist
            // first: a crash between these steps restores the conservative paused state on restart.
            await stateStore.SetPausedAsync(true, CancellationToken.None);
            control.Pause();
        }
        finally
        {
            _transition.Release();
        }
    }

    public async Task<QueueResumeResult> ResumeAsync(CancellationToken cancellationToken)
    {
        await _transition.WaitAsync(cancellationToken);
        try
        {
            if (!control.IsPaused)
            {
                return QueueResumeResult.Success;
            }

            var result = control.Resume();
            if (!result.Resumed)
            {
                return result;
            }

            try
            {
                await stateStore.SetPausedAsync(false, CancellationToken.None);
            }
            catch
            {
                // Keep memory/process state aligned with the still-durable pause. A subsequent
                // successful Resume can retry without a restart unexpectedly changing the answer.
                control.Pause();
                throw;
            }

            return result;
        }
        finally
        {
            _transition.Release();
        }
    }

    public async Task<AutomaticPauseGuardResult<T>> TryRunAutomaticActionAsync<T>(
        Func<Task<T>> action,
        CancellationToken cancellationToken)
        where T : class
    {
        await _transition.WaitAsync(cancellationToken);
        try
        {
            if (control.IsPaused)
            {
                return new AutomaticPauseGuardResult<T>(false, null);
            }

            EnterAction();
        }
        finally
        {
            _transition.Release();
        }

        try
        {
            return new AutomaticPauseGuardResult<T>(true, await action());
        }
        finally
        {
            ExitAction();
        }
    }

    /// <summary>
    /// As <see cref="TryRunAutomaticActionAsync{T}"/>, and one at a time among the callers of this
    /// method. Replacements use it: they were always serialized, and two of them racing over the
    /// same job is not a case they were written for. Waiting for the previous one does not count
    /// as in flight, so a pause requested meanwhile still stops this one from starting.
    /// </summary>
    public async Task<AutomaticPauseGuardResult<T>> TryRunSerialAutomaticActionAsync<T>(
        Func<Task<T>> action,
        CancellationToken cancellationToken)
        where T : class
    {
        await _serial.WaitAsync(cancellationToken);
        try
        {
            return await TryRunAutomaticActionAsync(action, cancellationToken);
        }
        finally
        {
            _serial.Release();
        }
    }

    public async Task<QueueResumeResult> ReleaseProcessesForShutdownAsync(CancellationToken cancellationToken)
    {
        await _transition.WaitAsync(cancellationToken);
        try
        {
            var result = control.ResumeProcessesForShutdown();
            if (control.IsPaused)
            {
                logger.LogInformation(
                    "Released suspended encodes for shutdown drain; the durable manual pause remains set for restart.");
            }
            return result;
        }
        finally
        {
            _transition.Release();
        }
    }
}
