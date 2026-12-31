namespace Optimisarr.Core.SuperResolution;

/// <summary>
/// Pipeline stages that run side by side. The first to fail stops the others, which then end as
/// cancelled or on a closed pipe, so <see cref="FirstFailure"/> is the one that says what happened.
/// </summary>
internal sealed class SuperResolutionStages(CancellationToken cancellationToken) : IDisposable
{
    private readonly CancellationTokenSource _stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
    private readonly List<Task> _started = [];
    private Exception? _firstFailure;

    public CancellationToken Token => _stop.Token;

    public Exception? FirstFailure => Volatile.Read(ref _firstFailure);

    public Task<T> Start<T>(Func<Task<T>> stage)
    {
        var running = RunAsync(stage);
        _started.RemoveAll(task => task.IsCompletedSuccessfully);
        _started.Add(running);
        return running;
    }

    /// <summary>
    /// Waits until no stage is running, whatever became of each. Stop their processes first: a stage
    /// blocked on a pipe may only end when the other side of it closes.
    /// </summary>
    public async Task SettleAsync() =>
        await ((Task)Task.WhenAll(_started)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

    public void Dispose() => _stop.Dispose();

    private async Task<T> RunAsync<T>(Func<Task<T>> stage)
    {
        // Off the caller's thread, so a stage that finds its data ready cannot delay starting the engine.
        await Task.Yield();
        try
        {
            return await stage();
        }
        catch (Exception error)
        {
            if (Interlocked.CompareExchange(ref _firstFailure, error, null) is null)
            {
                await _stop.CancelAsync();
            }
            throw;
        }
    }
}
