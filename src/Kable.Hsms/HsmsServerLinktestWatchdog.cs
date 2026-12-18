namespace Kable.Hsms;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Kable.Core;
using Kable.Exceptions;
using Kable.Hsms.Protocol;

/// <summary>
/// Manages periodic server-side HSMS Linktest.req (SessionId = 0xFFFF) probes and T6 response timeouts.
/// </summary>
internal sealed class HsmsServerLinktestWatchdog : IDisposable
{
    private readonly IServerSession<HsmsMessage> _session;
    private readonly HsmsOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly Func<uint> _nextSystemBytes;
    private readonly Func<bool> _isSelected;
    private readonly Action<HsmsProtocolErrorKind, string, HsmsHeader?, byte?> _onProtocolError;
    private readonly ConcurrentDictionary<uint, TaskCompletionSource<HsmsMessage>> _pending = new();
    private readonly object _sync = new();

    private ITimer? _timer;
    private CancellationTokenSource? _runCts;
    private Task? _activeProbeTask;
    private bool _disposed;

    public HsmsServerLinktestWatchdog(
        IServerSession<HsmsMessage> session,
        HsmsOptions options,
        TimeProvider timeProvider,
        Func<uint> nextSystemBytes,
        Func<bool> isSelected,
        Action<HsmsProtocolErrorKind, string, HsmsHeader?, byte?> onProtocolError)
    {
        _session = session;
        _options = options;
        _timeProvider = timeProvider;
        _nextSystemBytes = nextSystemBytes;
        _isSelected = isSelected;
        _onProtocolError = onProtocolError;
    }

    public void StartOrRestart()
    {
        lock (_sync)
        {
            StopCoreLocked();
            TimeSpan interval = _options.LinktestInterval;
            if (_disposed || !_isSelected() || !_session.IsConnected || interval <= TimeSpan.Zero)
            {
                return;
            }

            var newCts = new CancellationTokenSource();
            Interlocked.Exchange(ref _runCts, newCts)?.Dispose();
            var newTimer = _timeProvider.CreateTimer(
                static state => ((HsmsServerLinktestWatchdog)state!).OnTick(),
                this,
                interval,
                interval);
            Interlocked.Exchange(ref _timer, newTimer)?.Dispose();
        }
    }

    public void Stop()
    {
        lock (_sync)
        {
            StopCoreLocked();
        }
    }

    public bool TryCompleteResponse(HsmsMessage reply)
        => _pending.TryRemove(reply.Header.SystemBytes, out var tcs) && tcs.TrySetResult(reply);

    public bool TryFail(uint systemBytes, Exception exception)
        => _pending.TryRemove(systemBytes, out var tcs) && tcs.TrySetException(exception);

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            StopCoreLocked();
        }
    }

    private void OnTick()
    {
        CancellationToken ct;
        lock (_sync)
        {
            if (_disposed || !_isSelected() || !_session.IsConnected || _runCts is null || _runCts.IsCancellationRequested)
            {
                return;
            }

            if (_activeProbeTask is { IsCompleted: false })
            {
                return;
            }

            ct = _runCts.Token;
            _activeProbeTask = ExecuteProbeAsync(ct);
        }
    }

    private async Task ExecuteProbeAsync(CancellationToken ct)
    {
        uint systemBytes = _nextSystemBytes();
        var req = HsmsMessage.CreateLinktestRequest(systemBytes, HsmsHeader.ControlSessionId);
        var tcs = new TaskCompletionSource<HsmsMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[systemBytes] = tcs;

        try
        {
            if (ct.IsCancellationRequested || !_isSelected() || !_session.IsConnected)
            {
                return;
            }

            HsmsMessage reply = await SendAndAwaitReplyAsync(req, tcs, _options.T6ControlTimeout, ct).ConfigureAwait(false);
            if (reply.Header.SType != HsmsSType.LinktestRsp)
            {
                throw new HsmsException(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Unexpected HSMS SType {reply.Header.SType} in response to Linktest.req."),
                    reply.Header.SType);
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && (ex is DeviceTimeoutException or HsmsException))
        {
            _onProtocolError(HsmsProtocolErrorKind.LinktestTimeout, ex.Message, req.Header, null);
            _session.Disconnect(ex.Message);
        }
        catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException or ObjectDisposedException)
        {
            // Stopped, deselected, or session closed.
        }
        finally
        {
            _pending.TryRemove(new KeyValuePair<uint, TaskCompletionSource<HsmsMessage>>(systemBytes, tcs));
        }
    }

    private async Task<HsmsMessage> SendAndAwaitReplyAsync(
        HsmsMessage req,
        TaskCompletionSource<HsmsMessage> tcs,
        TimeSpan t6,
        CancellationToken ct)
    {
        if (t6 <= TimeSpan.Zero)
        {
            await _session.SendAsync(req, ct).ConfigureAwait(false);
            return await tcs.Task.WaitAsync(ct).ConfigureAwait(false);
        }

        using var t6Cts = new CancellationTokenSource();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, t6Cts.Token);
        ITimer t6Timer = _timeProvider.CreateTimer(
            static state => CancelSafe((CancellationTokenSource)state!),
            t6Cts,
            t6,
            Timeout.InfiniteTimeSpan);
        try
        {
            await _session.SendAsync(req, linked.Token).ConfigureAwait(false);
            return await tcs.Task.WaitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (t6Cts.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw new DeviceTimeoutException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"HSMS server Linktest T6 timeout ({t6.TotalMilliseconds:F0} ms) expired for session {_session.ConnectionId}."),
                t6,
                ex);
        }
        finally
        {
            await t6Timer.DisposeAsync().ConfigureAwait(false);
        }
    }

    private void StopCoreLocked()
    {
        _timer?.Dispose();
        _timer = null;
        if (_runCts is not null)
        {
            CancelSafe(_runCts);
            _runCts.Dispose();
            _runCts = null;
        }

        _activeProbeTask = null;
        foreach (var kvp in _pending)
        {
            if (_pending.TryRemove(kvp.Key, out var tcs))
            {
                tcs.TrySetCanceled(CancellationToken.None);
            }
        }
    }

    private static void CancelSafe(CancellationTokenSource cts)
    {
        try
        {
            _ = cts.CancelAsync();
        }
        catch (ObjectDisposedException)
        {
            // Concurrent disposal during shutdown.
        }
    }
}
