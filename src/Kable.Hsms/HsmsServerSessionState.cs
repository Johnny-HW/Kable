namespace Kable.Hsms;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Kable.Core;
using Kable.Exceptions;
using Kable.Hsms.Protocol;

internal sealed class HsmsServerSessionState : IDisposable
{
    private readonly IServerSession<HsmsMessage> _session;
    private readonly HsmsOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly Func<HsmsServerSessionState, HsmsMessage, CancellationToken, ValueTask> _dispatchAsync;
    private readonly Action<HsmsProtocolErrorKind, string, HsmsHeader?, byte?> _onProtocolError;
    private readonly Channel<HsmsMessage> _inboundChannel;
    private readonly ConcurrentDictionary<uint, TaskCompletionSource<HsmsMessage>> _pendingRequests = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _pumpTask;
    private ITimer? _t7Timer;
    private ITimer? _linktestTimer;
    private int _isSelected;
    private int _disposed;

    public IServerSession<HsmsMessage> Session => _session;
    public bool IsSelected => Volatile.Read(ref _isSelected) != 0;

    public HsmsServerSessionState(
        IServerSession<HsmsMessage> session,
        HsmsOptions options,
        TimeProvider timeProvider,
        Func<HsmsServerSessionState, HsmsMessage, CancellationToken, ValueTask> dispatchAsync,
        Action<HsmsProtocolErrorKind, string, HsmsHeader?, byte?> onProtocolError)
    {
        _session = session;
        _options = options;
        _timeProvider = timeProvider;
        _dispatchAsync = dispatchAsync;
        _onProtocolError = onProtocolError;
        _inboundChannel = Channel.CreateUnbounded<HsmsMessage>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false
        });
        _pumpTask = Task.Run(() => RunInboundLoopAsync(_cts.Token), _cts.Token);
        StartT7Timer();
    }

    public bool TryEnqueue(HsmsMessage message) => _inboundChannel.Writer.TryWrite(message);

    public bool TryMarkSelected()
    {
        bool transitioned = Interlocked.CompareExchange(ref _isSelected, 1, 0) == 0;
        if (transitioned)
        {
            StopT7Timer();
            StartLinktestTimer();
        }

        return transitioned;
    }

    public bool MarkDeselected(bool restartT7)
    {
        bool transitioned = Interlocked.CompareExchange(ref _isSelected, 0, 1) == 1;
        StopLinktestTimer();
        FailAllPending($"HSMS server session {_session.ConnectionId} deselected.");
        if (restartT7)
        {
            StartT7Timer();
        }

        return transitioned;
    }

    public bool TryRegisterPending(uint systemBytes, TaskCompletionSource<HsmsMessage> tcs)
    {
        if (!_pendingRequests.TryAdd(systemBytes, tcs))
        {
            return false;
        }

        if (Volatile.Read(ref _disposed) != 0 || !IsSelected || !_session.IsConnected)
        {
            _pendingRequests.TryRemove(new KeyValuePair<uint, TaskCompletionSource<HsmsMessage>>(systemBytes, tcs));
            return false;
        }

        return true;
    }

    public bool TryCompletePending(HsmsMessage reply)
        => _pendingRequests.TryRemove(reply.Header.SystemBytes, out var tcs) && tcs.TrySetResult(reply);

    public bool TryFailPending(uint systemBytes, Exception exception)
        => _pendingRequests.TryRemove(systemBytes, out var tcs) && tcs.TrySetException(exception);

    public bool TryFailPending(uint systemBytes, TaskCompletionSource<HsmsMessage> expected, Exception exception)
        => _pendingRequests.TryRemove(new KeyValuePair<uint, TaskCompletionSource<HsmsMessage>>(systemBytes, expected))
           && expected.TrySetException(exception);

    public bool TryCancelPending(uint systemBytes, TaskCompletionSource<HsmsMessage> expected, CancellationToken ct)
        => _pendingRequests.TryRemove(new KeyValuePair<uint, TaskCompletionSource<HsmsMessage>>(systemBytes, expected))
           && expected.TrySetCanceled(ct);

    public void TryRemovePending(uint systemBytes, TaskCompletionSource<HsmsMessage> expected)
        => _pendingRequests.TryRemove(new KeyValuePair<uint, TaskCompletionSource<HsmsMessage>>(systemBytes, expected));

    public void FailAllPending(string reason)
    {
        foreach (var kvp in _pendingRequests)
        {
            if (_pendingRequests.TryRemove(kvp.Key, out var tcs))
            {
                tcs.TrySetException(new DeviceDisconnectedException(reason));
            }
        }
    }

    private void StartT7Timer()
    {
        if (_options.T7NotSelectedTimeout <= TimeSpan.Zero || Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        _t7Timer?.Dispose();
        _t7Timer = _timeProvider.CreateTimer(
            static state => ((HsmsServerSessionState)state!).OnT7Expired(),
            this,
            _options.T7NotSelectedTimeout,
            Timeout.InfiniteTimeSpan);
    }

    private void StopT7Timer()
    {
        _t7Timer?.Dispose();
        _t7Timer = null;
    }

    private void StartLinktestTimer()
    {
        if (_options.LinktestInterval <= TimeSpan.Zero || Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        _linktestTimer?.Dispose();
        _linktestTimer = _timeProvider.CreateTimer(
            static state => ((HsmsServerSessionState)state!).OnLinktestTick(),
            this,
            _options.LinktestInterval,
            _options.LinktestInterval);
    }

    private void StopLinktestTimer()
    {
        _linktestTimer?.Dispose();
        _linktestTimer = null;
    }

    private void OnT7Expired()
    {
        if (IsSelected || Volatile.Read(ref _disposed) != 0 || !_session.IsConnected)
        {
            return;
        }

        _onProtocolError(
            HsmsProtocolErrorKind.NotSelectedTimeoutT7,
            $"HSMS server T7 not-selected timeout ({_options.T7NotSelectedTimeout.TotalMilliseconds:F0} ms) expired for session {_session.ConnectionId}.",
            null,
            null);
        _session.Disconnect("HSMS T7 not-selected timeout");
    }

    private void OnLinktestTick()
    {
        if (!IsSelected || Volatile.Read(ref _disposed) != 0 || !_session.IsConnected)
        {
            return;
        }

        uint systemBytes = unchecked((uint)Environment.TickCount);
        var req = HsmsMessage.CreateLinktestRequest(systemBytes, _options.SessionId);
        _ = SendLinktestSafeAsync(req);
    }

    private async Task SendLinktestSafeAsync(HsmsMessage req)
    {
        try
        {
            await _session.SendAsync(req, _cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException or ObjectDisposedException)
        {
            // Session closed
        }
    }

    private async Task RunInboundLoopAsync(CancellationToken ct)
    {
        try
        {
            await foreach (var message in _inboundChannel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                await _dispatchAsync(this, message, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Normal shutdown
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            // Session disconnected while dispatching
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        Interlocked.Exchange(ref _isSelected, 0);
        _inboundChannel.Writer.TryComplete();
        StopT7Timer();
        StopLinktestTimer();
        FailAllPending($"HSMS server session {_session.ConnectionId} disconnected.");
        _cts.Cancel();
        _cts.Dispose();
        _ = _pumpTask;
    }
}
