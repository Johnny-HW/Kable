namespace Kable.OpcUa;

using Opc.Ua;
using Opc.Ua.Client;

public sealed partial class OpcUaClientBridge
{
    private void EnsureRecoveryLoopStarted()
    {
        if (!_security.EnableAutoReconnect || Volatile.Read(ref _isDisposed) != 0) return;
        lock (_lifetime)
        {
            if (Volatile.Read(ref _isDisposed) != 0) return;
            _recovery ??= RecoveryLoopAsync(_shutdown.Token);
        }
    }

    private void OnKeepAlive(ISession session, KeepAliveEventArgs args)
    {
        if (!ReferenceEquals(session, _session)) return;
        RecordKeepAliveStatus(ServiceResult.IsBad(args.Status));
    }

    internal void RecordKeepAliveStatus(bool isBad)
    {
        if (!isBad)
        {
            Interlocked.Exchange(ref _consecutiveBadKeepAlives, 0);
            return;
        }

        int badCount = Interlocked.Increment(ref _consecutiveBadKeepAlives);
        if (badCount >= _security.MaxConsecutiveBadKeepAlives)
        {
            Interlocked.Exchange(ref _overrideConnected, 0);
            Volatile.Write(ref _needsReconnect, 1);
            SignalRecovery();
        }
    }

    private void SignalRecovery()
    {
        if (Volatile.Read(ref _isDisposed) != 0) return;
        try
        {
            if (_reconnectSignal.CurrentCount == 0)
            {
                _reconnectSignal.Release();
            }
        }
        catch (SemaphoreFullException)
        {
            // Another keepalive/error already signaled recovery.
        }
        catch (ObjectDisposedException)
        {
            // Bridge is shutting down.
        }
    }

    private async Task RecoveryLoopAsync(CancellationToken ct)
    {
        int attempt = 0;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (IsConnected)
                {
                    attempt = 0;
                    await WaitForReconnectOrCheckAsync(ct).ConfigureAwait(false);
                    continue;
                }

                var delay = ComputeReconnectDelay(attempt, _security.ReconnectInitialDelay, _security.ReconnectMaxDelay);
                await DelayAsync(delay, _timeProvider, ct).ConfigureAwait(false);

                await _sessionGate.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    if (!IsConnected)
                    {
                        await ConnectAndRestoreAsync(ct).ConfigureAwait(false);
                    }

                    attempt = 0;
                }
                catch (Exception error) when (!ct.IsCancellationRequested)
                {
                    LastRecoveryError = error;
                    attempt++;
                }
                finally
                {
                    _sessionGate.Release();
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }

    private async Task WaitForReconnectOrCheckAsync(CancellationToken ct)
    {
        using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var signalTask = _reconnectSignal.WaitAsync(waitCts.Token);
        var delayTask = DelayAsync(TimeSpan.FromMilliseconds(_security.KeepAliveIntervalMs), _timeProvider, waitCts.Token);
        var completed = await Task.WhenAny(signalTask, delayTask).ConfigureAwait(false);
        await waitCts.CancelAsync().ConfigureAwait(false);

        try
        {
            await completed.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Branch lost race.
        }

        var other = ReferenceEquals(completed, signalTask) ? delayTask : signalTask;
        try
        {
            await other.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Expected cancellation when the winning branch finishes.
        }
    }

    internal static TimeSpan ComputeReconnectDelay(
        int attempt,
        TimeSpan initialDelay,
        TimeSpan maxDelay,
        Func<double>? jitterSample = null)
    {
        int clampedAttempt = Math.Clamp(attempt, 0, 30);
        double baseMs = initialDelay.TotalMilliseconds * Math.Pow(2, clampedAttempt);
        double cappedMs = Math.Min(baseMs, maxDelay.TotalMilliseconds);
        double sample = jitterSample != null ? Math.Clamp(jitterSample(), 0.0, 1.0) : Random.Shared.NextDouble();
        double jitteredMs = cappedMs * (0.8 + (0.2 * sample));
        return TimeSpan.FromMilliseconds(Math.Clamp(jitteredMs, 1.0, maxDelay.TotalMilliseconds));
    }

    private static async Task DelayAsync(TimeSpan delay, TimeProvider timeProvider, CancellationToken ct)
    {
        if (delay <= TimeSpan.Zero) return;
        await Task.Delay(delay, timeProvider, ct).ConfigureAwait(false);
    }
}
