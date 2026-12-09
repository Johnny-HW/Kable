namespace Kable.Engine.Lifecycle;

using System;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// Coordinates single-life session state transitions, concurrent start synchronization, and idempotent teardown.
/// </summary>
internal sealed class SessionLifecycleCoordinator : IDisposable
{
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private readonly TaskCompletionSource<bool> _startTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<bool> _cleanupTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _sessionCts = new();
    private int _lifecycleState = (int)SessionLifecycleState.Created;
    private int _isDisposed;
    private int _isConnected;
    private Exception? _disconnectReason;
    private Exception? _backgroundCleanupError;

    internal CancellationToken SessionToken => _sessionCts.Token;
    internal bool IsConnectedFlag => Volatile.Read(ref _isConnected) == 1;
    internal Exception? DisconnectReason => Volatile.Read(ref _disconnectReason);
    internal Exception? LastCleanupError => Volatile.Read(ref _backgroundCleanupError);
    internal Task CleanupTask => _cleanupTcs.Task;
    internal bool IsCleanupCompletedOrDisposed => Volatile.Read(ref _isDisposed) == 1 || _cleanupTcs.Task.IsCompleted;

    internal SessionLifecycleState State
    {
        get
        {
            var state = (SessionLifecycleState)Volatile.Read(ref _lifecycleState);
            return state == SessionLifecycleState.Running && Volatile.Read(ref _isConnected) == 0
                ? SessionLifecycleState.Stopping
                : state;
        }
    }

    internal CancellationTokenSource CreateLinkedSessionCts(CancellationToken ct)
        => CancellationTokenSource.CreateLinkedTokenSource(ct, _sessionCts.Token);

    internal async ValueTask<StartGateOutcome> TryEnterStartAsync(Action onStarting, CancellationToken ct)
    {
        await _lifecycleLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var currentState = (SessionLifecycleState)Volatile.Read(ref _lifecycleState);
            if (currentState == SessionLifecycleState.Running)
            {
                if (!IsConnectedFlag)
                    throw new InvalidOperationException("Disconnected sessions cannot restart. Dispose this session and create a new session.");
                return StartGateOutcome.AlreadyRunning;
            }
            if (currentState == SessionLifecycleState.Starting) return StartGateOutcome.WaitForStarter;
            if (currentState == SessionLifecycleState.Created)
            {
                Volatile.Write(ref _lifecycleState, (int)SessionLifecycleState.Starting);
                onStarting();
                return StartGateOutcome.Starter;
            }

            throw new InvalidOperationException($"Cannot start KableSession in state '{currentState}'. Session has a single-life contract.");
        }
        finally { _lifecycleLock.Release(); }
    }

    internal async Task WaitForStarterAsync(
        Func<Task, CancellationToken, Task> waitWithCancellationAsync,
        CancellationToken callerCt,
        CancellationToken linkedCt)
    {
        try { await waitWithCancellationAsync(_startTcs.Task, linkedCt).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!callerCt.IsCancellationRequested && _startTcs.Task.IsCompleted)
        {
            // Cleanup cancellation must not hide the already-published start outcome.
            await _startTcs.Task.ConfigureAwait(false);
        }
    }

    internal void PublishStartFailure(Exception ex) => _startTcs.TrySetException(ex);

    internal async ValueTask<bool> TryCommitRunningAsync(Action registerContext, Action onRunning)
    {
        bool lockAcquired = false;
        if (Volatile.Read(ref _isDisposed) == 0)
        {
            try
            {
                await _lifecycleLock.WaitAsync(CancellationToken.None).ConfigureAwait(false);
                lockAcquired = true;
            }
            catch (ObjectDisposedException) { lockAcquired = false; }
        }

        if (!lockAcquired)
        {
            Volatile.Write(ref _isConnected, 0);
            return false;
        }

        try
        {
            var currentState = (SessionLifecycleState)Volatile.Read(ref _lifecycleState);
            if (currentState == SessionLifecycleState.Starting && Volatile.Read(ref _isDisposed) == 0)
            {
                registerContext();
                Volatile.Write(ref _isConnected, 1);
                Volatile.Write(ref _lifecycleState, (int)SessionLifecycleState.Running);
                onRunning();
                _startTcs.TrySetResult(true);
                return true;
            }
            Volatile.Write(ref _isConnected, 0);
            return false;
        }
        finally
        {
            try { _lifecycleLock.Release(); }
            catch (ObjectDisposedException) { /* Lifecycle lock may already be disposed after cleanup timeout. */ }
        }
    }

    internal bool TryMarkDisconnected(Exception reason)
    {
        if (Interlocked.Exchange(ref _isConnected, 0) != 1) return false;
        Volatile.Write(ref _disconnectReason, reason);
        return true;
    }

    internal void CancelSession() => SessionTeardownHelper.CancelCtsSync(_sessionCts);

    internal void QueueBackgroundCleanup(Func<Exception?, Task> cleanupAction, Exception? reason)
    {
        _ = Task.Run(async () =>
        {
            try { await cleanupAction(reason).ConfigureAwait(false); }
            catch (Exception cleanupError) { Volatile.Write(ref _backgroundCleanupError, cleanupError); }
        }, CancellationToken.None);
    }

    internal async ValueTask<bool> TryBeginCleanupAsync()
    {
        await _lifecycleLock.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            var currentState = (SessionLifecycleState)Volatile.Read(ref _lifecycleState);
            if (currentState is SessionLifecycleState.Disposed or SessionLifecycleState.Stopped or SessionLifecycleState.Stopping)
                return false;

            Volatile.Write(ref _lifecycleState, (int)SessionLifecycleState.Stopping);
            CancelSession();
            return true;
        }
        finally { _lifecycleLock.Release(); }
    }

    internal ValueTask WaitForInFlightStartAsync(TimeSpan timeout)
        => SessionTeardownHelper.WaitForTaskCompletionAsync(_startTcs.Task, timeout);

    internal async ValueTask MarkStoppedAndPublishResultAsync(Exception? finalException)
    {
        await _lifecycleLock.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            Volatile.Write(ref _lifecycleState, (int)SessionLifecycleState.Stopped);
            Volatile.Write(ref _isConnected, 0);
        }
        finally { _lifecycleLock.Release(); }

        if (finalException != null) _cleanupTcs.TrySetException(finalException);
        else _cleanupTcs.TrySetResult(true);
    }

    internal void PublishCleanupException(Exception ex) => _cleanupTcs.TrySetException(ex);

    internal bool TryMarkDisposed()
    {
        if (Interlocked.Exchange(ref _isDisposed, 1) != 0) return false;
        Volatile.Write(ref _lifecycleState, (int)SessionLifecycleState.Disposed);
        return true;
    }

    public void Dispose()
    {
        SessionTeardownHelper.DisposeQuietly(_lifecycleLock, "LifecycleLock");
        SessionTeardownHelper.DisposeQuietly(_sessionCts, "SessionCts");
    }
}
