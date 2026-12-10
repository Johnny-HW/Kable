namespace Kable.Hsms;

using System;
using System.Threading;
using System.Threading.Tasks;
using Kable.Engine;
using Kable.Exceptions;
using Kable.Hsms.Protocol;

public sealed partial class HsmsClient
{
    private void RecordDisconnectedTimestamp()
    {
        Volatile.Write(ref _lastDisconnectedTimestamp, _timeProvider.GetTimestamp());
        Volatile.Write(ref _hasDisconnectedOnce, 1);
    }

    private async Task WaitForT5ConnectSeparationAsync(CancellationToken ct)
    {
        if (_options.T5ConnectSeparation <= TimeSpan.Zero || Volatile.Read(ref _hasDisconnectedOnce) == 0)
        {
            return;
        }

        var elapsed = _timeProvider.GetElapsedTime(Volatile.Read(ref _lastDisconnectedTimestamp));
        var remaining = _options.T5ConnectSeparation - elapsed;
        if (remaining > TimeSpan.Zero)
        {
            await Task.Delay(remaining, _timeProvider, ct).ConfigureAwait(false);
        }
    }

    private async Task<HsmsMessage> RequestWithTimeProviderTimeoutAsync(
        IDeviceSession<HsmsMessage> session,
        HsmsMessage request,
        TimeSpan timeout,
        CancellationToken ct)
    {
        if (timeout <= TimeSpan.Zero || ReferenceEquals(_timeProvider, TimeProvider.System))
        {
            return await session.RequestAsync<HsmsMessage>(request, timeout, ct).ConfigureAwait(false);
        }

        using var timeoutCts = new CancellationTokenSource();
        var timer = _timeProvider.CreateTimer(
            CancelTimeoutCallback,
            timeoutCts,
            timeout,
            Timeout.InfiniteTimeSpan);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);

        try
        {
            return await session.RequestAsync<HsmsMessage>(request, timeout, linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw new DeviceTimeoutException(
                $"HSMS control request {request} timed out after {timeout.TotalMilliseconds:F0} ms.",
                timeout,
                ex);
        }
        finally
        {
            await timer.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static void CancelTimeoutCallback(object? state)
        => _ = ((CancellationTokenSource)state!).CancelAsync();

    private async Task StartT7WatchdogAsync(IDeviceSession<HsmsMessage> session)
    {
        if (_options.T7NotSelectedTimeout <= TimeSpan.Zero || _isSelected)
        {
            return;
        }

        if (_t7Cts != null)
        {
            await _t7Cts.CancelAsync().ConfigureAwait(false);
            _t7Cts.Dispose();
        }

        var cts = new CancellationTokenSource();
        _t7Cts = cts;
        var token = cts.Token;
        _t7Task = Task.Run(() => RunT7WatchdogAsync(session, token), token);
    }

    private async Task RunT7WatchdogAsync(IDeviceSession<HsmsMessage> session, CancellationToken ct)
    {
        try
        {
            await Task.Delay(_options.T7NotSelectedTimeout, _timeProvider, ct).ConfigureAwait(false);
            if (_isSelected || !session.IsConnected || ct.IsCancellationRequested)
            {
                return;
            }

            NotifyProtocolError(
                HsmsProtocolErrorKind.NotSelectedTimeoutT7,
                $"HSMS T7 not-selected timeout ({_options.T7NotSelectedTimeout.TotalMilliseconds:F0} ms) expired.");
            ScheduleBackgroundDisconnect();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Selected or stopped
        }
    }

    private void StartLinktestLoop(IDeviceSession<HsmsMessage> session)
    {
        if (_options.LinktestInterval <= TimeSpan.Zero || !_isSelected)
        {
            return;
        }

        if (_linktestTask != null && !_linktestTask.IsCompleted)
        {
            return;
        }

        _linktestCts?.Dispose();
        var cts = new CancellationTokenSource();
        _linktestCts = cts;
        var token = cts.Token;
        _linktestTask = Task.Run(() => RunLinktestLoopAsync(session, token), token);
    }

    private async Task RunLinktestLoopAsync(IDeviceSession<HsmsMessage> session, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && _isSelected && session.IsConnected)
            {
                await Task.Delay(_options.LinktestInterval, _timeProvider, ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested || !_isSelected || !session.IsConnected)
                {
                    break;
                }

                try
                {
                    await SendLinktestCoreAsync(session, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is DeviceTimeoutException or HsmsException)
                {
                    NotifyProtocolError(
                        HsmsProtocolErrorKind.LinktestTimeout,
                        $"HSMS active Linktest failed or timed out: {ex.Message}");
                    ScheduleBackgroundDisconnect();
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Normal stop
        }
        catch (DeviceDisconnectedException)
        {
            // Session already disconnected
        }
    }

    private void ScheduleBackgroundDisconnect()
    {
        if (Interlocked.Exchange(ref _backgroundDisconnectScheduled, 1) == 0)
        {
            _ = DisconnectFromWatchdogAsync();
        }
    }

    private async Task DisconnectFromWatchdogAsync()
    {
        try
        {
            await DisconnectAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is DeviceDisconnectedException or OperationCanceledException or ObjectDisposedException)
        {
            // Expected during teardown
        }
    }

    private void NotifyProtocolError(
        HsmsProtocolErrorKind kind,
        string message,
        HsmsHeader? offendingHeader = null,
        byte? rejectReason = null)
    {
        var args = new HsmsProtocolErrorEventArgs(kind, message, offendingHeader, rejectReason);
        OnProtocolError?.Invoke(args);
        ProtocolError?.Invoke(this, args);
    }

    private Task CancelT7WatchdogAsync()
        => _t7Cts?.CancelAsync() ?? Task.CompletedTask;

    private Task CancelLinktestLoopAsync()
        => _linktestCts?.CancelAsync() ?? Task.CompletedTask;

    private async Task CancelAndClearWatchdogsAsync()
    {
        if (_t7Cts != null)
        {
            await _t7Cts.CancelAsync().ConfigureAwait(false);
        }

        if (_linktestCts != null)
        {
            await _linktestCts.CancelAsync().ConfigureAwait(false);
        }
    }

    private async Task StopBackgroundLoopsAsync()
    {
        await StopLoopAsync(_t7Cts, _t7Task).ConfigureAwait(false);
        _t7Cts?.Dispose();
        _t7Cts = null;
        _t7Task = null;

        await StopLoopAsync(_linktestCts, _linktestTask).ConfigureAwait(false);
        _linktestCts?.Dispose();
        _linktestCts = null;
        _linktestTask = null;

        await StopLoopAsync(_streamCts, _streamTask).ConfigureAwait(false);
        _streamCts?.Dispose();
        _streamCts = null;
        _streamTask = null;
    }

    private async Task StopLoopAsync(CancellationTokenSource? cts, Task? task)
    {
        if (cts != null)
        {
            await cts.CancelAsync().ConfigureAwait(false);
        }

        if (task != null)
        {
            try
            {
                await task.ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or DeviceDisconnectedException)
            {
                if (_logger is not null)
                {
                    LogStreamConsumerStopped(_logger, ex);
                }
            }
        }
    }
}
