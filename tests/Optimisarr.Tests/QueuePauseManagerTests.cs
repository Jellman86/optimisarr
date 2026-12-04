using Microsoft.Extensions.Logging.Abstractions;
using Optimisarr.Api.Queue;
using Optimisarr.Api.Realtime;

namespace Optimisarr.Tests;

public sealed class QueuePauseManagerTests
{
    private sealed class RecordingStore(List<string>? events = null) : IQueuePauseStateStore
    {
        public bool Paused { get; set; }
        public bool FailWrites { get; set; }
        public List<bool> Writes { get; } = [];
        public List<CancellationToken> WriteTokens { get; } = [];

        public Task<bool> GetPausedAsync(CancellationToken cancellationToken) => Task.FromResult(Paused);

        public Task SetPausedAsync(bool paused, CancellationToken cancellationToken)
        {
            events?.Add($"persist:{paused}");
            Writes.Add(paused);
            WriteTokens.Add(cancellationToken);
            if (FailWrites)
            {
                throw new IOException("database unavailable");
            }

            Paused = paused;
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingSignals(List<string>? events = null) : IProcessSignals
    {
        public bool Supported => true;
        public bool ResumeSucceeds { get; set; } = true;
        public List<int> Suspended { get; } = [];

        public bool TrySuspend(int pid)
        {
            events?.Add($"suspend:{pid}");
            Suspended.Add(pid);
            return true;
        }

        public bool TryResume(int pid)
        {
            events?.Add($"resume:{pid}");
            return ResumeSucceeds;
        }
    }

    private static (QueuePauseManager Manager, QueuePauseControl Control) Create(
        IQueuePauseStateStore store,
        IProcessSignals signals,
        ActiveEncodeRegistry? encodes = null)
    {
        var control = new QueuePauseControl(
            encodes ?? new ActiveEncodeRegistry(),
            signals,
            NullLogger<QueuePauseControl>.Instance);
        return (
            new QueuePauseManager(control, store, NullLogger<QueuePauseManager>.Instance),
            control);
    }

    [Fact]
    public async Task Pause_is_persisted_before_any_encode_is_suspended()
    {
        List<string> events = [];
        var encodes = new ActiveEncodeRegistry();
        encodes.Track(100, hardwareEncoder: false);
        var store = new RecordingStore(events);
        var (manager, _) = Create(store, new RecordingSignals(events), encodes);

        await manager.PauseAsync(CancellationToken.None);

        Assert.Equal(["persist:True", "suspend:100"], events);
    }

    [Fact]
    public async Task A_pause_persistence_failure_leaves_the_queue_and_encode_running()
    {
        var encodes = new ActiveEncodeRegistry();
        encodes.Track(100, hardwareEncoder: false);
        var store = new RecordingStore { FailWrites = true };
        var signals = new RecordingSignals();
        var (manager, control) = Create(store, signals, encodes);

        await Assert.ThrowsAsync<IOException>(() => manager.PauseAsync(CancellationToken.None));

        Assert.False(control.IsPaused);
        Assert.Empty(signals.Suspended);
    }

    [Fact]
    public async Task A_resume_signal_failure_keeps_the_durable_pause_and_dispatch_blocked()
    {
        var encodes = new ActiveEncodeRegistry();
        encodes.Track(100, hardwareEncoder: false);
        var store = new RecordingStore { Paused = true };
        var signals = new RecordingSignals { ResumeSucceeds = false };
        var (manager, control) = Create(store, signals, encodes);
        control.Pause();
        store.Writes.Clear();

        var result = await manager.ResumeAsync(CancellationToken.None);

        Assert.False(result.Resumed);
        Assert.True(control.IsPaused);
        Assert.True(store.Paused);
        Assert.Empty(store.Writes);
    }

    [Fact]
    public async Task A_resume_persistence_failure_suspends_the_encode_again()
    {
        var encodes = new ActiveEncodeRegistry();
        encodes.Track(100, hardwareEncoder: false);
        var store = new RecordingStore { Paused = true };
        var signals = new RecordingSignals();
        var (manager, control) = Create(store, signals, encodes);
        control.Pause();
        store.FailWrites = true;

        await Assert.ThrowsAsync<IOException>(() => manager.ResumeAsync(CancellationToken.None));

        Assert.True(control.IsPaused);
        Assert.Equal([100, 100], signals.Suspended);
    }

    [Fact]
    public async Task Resuming_an_unpaused_queue_is_an_idempotent_no_op_even_if_storage_is_unavailable()
    {
        var store = new RecordingStore { FailWrites = true };
        var (manager, control) = Create(store, new RecordingSignals());

        var result = await manager.ResumeAsync(CancellationToken.None);

        Assert.True(result.Resumed);
        Assert.False(control.IsPaused);
        Assert.Empty(store.Writes);
    }

    [Fact]
    public async Task State_writes_cannot_be_cancelled_after_a_transition_has_started()
    {
        var store = new RecordingStore();
        var (manager, _) = Create(store, new RecordingSignals());
        using var request = new CancellationTokenSource();

        await manager.PauseAsync(request.Token);

        Assert.False(store.WriteTokens.Single().CanBeCanceled);
    }

    [Fact]
    public async Task Automatic_work_never_starts_while_the_queue_is_paused()
    {
        var store = new RecordingStore();
        var (manager, _) = Create(store, new RecordingSignals());
        await manager.PauseAsync(CancellationToken.None);
        var ran = false;

        var result = await manager.TryRunAutomaticActionAsync(
            () =>
            {
                ran = true;
                return Task.FromResult("replaced");
            },
            CancellationToken.None);

        Assert.False(result.Started);
        Assert.False(ran);
    }

    [Fact]
    public async Task Pause_waits_for_an_already_started_automatic_action_to_finish()
    {
        var store = new RecordingStore();
        var (manager, _) = Create(store, new RecordingSignals());
        var actionStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseAction = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var action = manager.TryRunAutomaticActionAsync(
            async () =>
            {
                actionStarted.SetResult();
                await releaseAction.Task;
                return "replaced";
            },
            CancellationToken.None);
        await actionStarted.Task;

        var pause = manager.PauseAsync(CancellationToken.None);
        Assert.False(pause.IsCompleted);
        releaseAction.SetResult();
        await action;
        await pause;

        Assert.True(manager.IsPaused);
    }

    // A replacement hashing a film on the array held the one lock for minutes, and every
    // worker's claim timed out behind it.
    [Fact]
    public async Task A_claim_does_not_wait_for_a_replacement_in_flight()
    {
        var (manager, _) = Create(new RecordingStore(), new RecordingSignals());
        var replacementStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseReplacement = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var replacement = manager.TryRunSerialAutomaticActionAsync(
            async () =>
            {
                replacementStarted.SetResult();
                await releaseReplacement.Task;
                return "replaced";
            },
            CancellationToken.None);
        await replacementStarted.Task;

        var claim = await manager.TryRunAutomaticActionAsync(() => Task.FromResult("claimed"), CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(claim.Started);
        Assert.Equal("claimed", claim.Value);
        Assert.False(replacement.IsCompleted);
        releaseReplacement.SetResult();
        Assert.True((await replacement).Started);
    }

    [Fact]
    public async Task Replacements_still_run_one_at_a_time()
    {
        var (manager, _) = Create(new RecordingStore(), new RecordingSignals());
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondRan = false;
        var first = manager.TryRunSerialAutomaticActionAsync(
            async () =>
            {
                firstStarted.SetResult();
                await releaseFirst.Task;
                return "first";
            },
            CancellationToken.None);
        await firstStarted.Task;

        var second = manager.TryRunSerialAutomaticActionAsync(
            () =>
            {
                secondRan = true;
                return Task.FromResult("second");
            },
            CancellationToken.None);
        await Task.Delay(100);
        Assert.False(secondRan);

        releaseFirst.SetResult();
        await first;
        Assert.True((await second).Started);
        Assert.True(secondRan);
    }

    [Fact]
    public async Task A_replacement_waiting_its_turn_does_not_start_after_a_pause()
    {
        var (manager, _) = Create(new RecordingStore(), new RecordingSignals());
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondRan = false;
        var first = manager.TryRunSerialAutomaticActionAsync(
            async () =>
            {
                firstStarted.SetResult();
                await releaseFirst.Task;
                return "first";
            },
            CancellationToken.None);
        await firstStarted.Task;
        var second = manager.TryRunSerialAutomaticActionAsync(
            () =>
            {
                secondRan = true;
                return Task.FromResult("second");
            },
            CancellationToken.None);

        var pause = manager.PauseAsync(CancellationToken.None);
        Assert.False(pause.IsCompleted);
        releaseFirst.SetResult();
        await first;
        await pause;

        Assert.False((await second).Started);
        Assert.False(secondRan);
        Assert.True(manager.IsPaused);
    }

    [Fact]
    public async Task Pause_waits_for_a_claim_and_a_replacement_running_together()
    {
        var store = new RecordingStore();
        var (manager, _) = Create(store, new RecordingSignals());
        var releaseClaim = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseReplacement = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new CountdownEvent(2);
        var replacement = manager.TryRunSerialAutomaticActionAsync(async () => { started.Signal(); await releaseReplacement.Task; return "r"; }, CancellationToken.None);
        var claim = manager.TryRunAutomaticActionAsync(async () => { started.Signal(); await releaseClaim.Task; return "c"; }, CancellationToken.None);
        Assert.True(started.Wait(TimeSpan.FromSeconds(5)));

        var pause = manager.PauseAsync(CancellationToken.None);
        releaseClaim.SetResult();
        await claim;
        await Task.Delay(100);
        Assert.False(pause.IsCompleted);
        Assert.Empty(store.Writes);

        releaseReplacement.SetResult();
        await replacement;
        await pause;
        Assert.True(manager.IsPaused);
        Assert.Equal([true], store.Writes);
    }

    [Fact]
    public async Task A_cancelled_pause_while_work_drains_changes_nothing()
    {
        var store = new RecordingStore();
        var (manager, _) = Create(store, new RecordingSignals());
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var action = manager.TryRunAutomaticActionAsync(async () => { started.SetResult(); await release.Task; return "c"; }, CancellationToken.None);
        await started.Task;
        using var cancel = new CancellationTokenSource();

        var pause = manager.PauseAsync(cancel.Token);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pause);

        Assert.False(manager.IsPaused);
        Assert.Empty(store.Writes);
        release.SetResult();
        await action;
        var next = await manager.TryRunAutomaticActionAsync(() => Task.FromResult("next"), CancellationToken.None);
        Assert.True(next.Started);
    }

    [Fact]
    public async Task A_second_pause_after_a_cancelled_pause_still_waits_for_the_active_action()
    {
        var store = new RecordingStore();
        var (manager, _) = Create(store, new RecordingSignals());
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var action = manager.TryRunAutomaticActionAsync(async () => { started.SetResult(); await release.Task; return "c"; }, CancellationToken.None);
        await started.Task;
        using var cancel = new CancellationTokenSource();

        var firstPause = manager.PauseAsync(cancel.Token);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => firstPause);

        var secondPause = manager.PauseAsync(CancellationToken.None);
        await Task.Delay(100);
        Assert.False(secondPause.IsCompleted);
        Assert.Empty(store.Writes);

        release.SetResult();
        await action;
        await secondPause;
        Assert.True(manager.IsPaused);
        Assert.Equal([true], store.Writes);
    }

    [Fact]
    public async Task A_throwing_automatic_action_still_allows_a_later_pause_and_serial_action()
    {
        var store = new RecordingStore();
        var (manager, _) = Create(store, new RecordingSignals());

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            manager.TryRunAutomaticActionAsync<string>(() => throw new InvalidOperationException("sync boom"), CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            manager.TryRunSerialAutomaticActionAsync<string>(async () =>
            {
                await Task.Yield();
                throw new InvalidOperationException("async boom");
            }, CancellationToken.None));

        var followUp = await manager.TryRunSerialAutomaticActionAsync(() => Task.FromResult("ok"), CancellationToken.None);
        Assert.True(followUp.Started);

        await manager.PauseAsync(CancellationToken.None);
        Assert.True(manager.IsPaused);
    }

    [Fact]
    public async Task A_failed_pause_write_after_draining_leaves_actions_and_future_pauses_working()
    {
        var store = new RecordingStore { FailWrites = true };
        var (manager, _) = Create(store, new RecordingSignals());

        await Assert.ThrowsAsync<IOException>(() => manager.PauseAsync(CancellationToken.None));
        Assert.False(manager.IsPaused);

        var action = await manager.TryRunAutomaticActionAsync(() => Task.FromResult("ran"), CancellationToken.None);
        Assert.True(action.Started);

        store.FailWrites = false;
        await manager.PauseAsync(CancellationToken.None);
        Assert.True(manager.IsPaused);
    }

    [Fact]
    public async Task Shutdown_release_does_not_clear_the_durable_pause()
    {
        var encodes = new ActiveEncodeRegistry();
        encodes.Track(100, hardwareEncoder: false);
        var store = new RecordingStore { Paused = true };
        var (manager, control) = Create(store, new RecordingSignals(), encodes);
        control.Pause();
        store.Writes.Clear();

        var result = await manager.ReleaseProcessesForShutdownAsync(CancellationToken.None);

        Assert.True(result.Resumed);
        Assert.True(manager.IsPaused);
        Assert.True(store.Paused);
        Assert.Empty(store.Writes);
    }
}
