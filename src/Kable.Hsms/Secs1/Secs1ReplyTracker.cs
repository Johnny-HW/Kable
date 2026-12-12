namespace Kable.Hsms.Secs1;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Kable.Exceptions;
using Kable.Hsms.Protocol;

internal sealed class Secs1ReplyTracker
{
    private readonly ConcurrentDictionary<uint, TaskCompletionSource<HsmsMessage>> _pending = new();
    private readonly TimeSpan _t3Timeout;
    private readonly TimeProvider _timeProvider;
    private readonly Action<Secs1ProtocolErrorKind, string, Secs1BlockHeader?> _onProtocolError;

    public Secs1ReplyTracker(
        TimeSpan t3Timeout,
        TimeProvider timeProvider,
        Action<Secs1ProtocolErrorKind, string, Secs1BlockHeader?> onProtocolError)
    {
        _t3Timeout = t3Timeout;
        _timeProvider = timeProvider;
        _onProtocolError = onProtocolError;
    }

    public TaskCompletionSource<HsmsMessage> Register(uint systemBytes)
    {
        var tcs = new TaskCompletionSource<HsmsMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_pending.TryAdd(systemBytes, tcs))
        {
            throw new InvalidOperationException("Duplicate SECS-I SystemBytes allocation.");
        }

        return tcs;
    }

    public void Remove(uint systemBytes, TaskCompletionSource<HsmsMessage> tcs)
        => _pending.TryRemove(new KeyValuePair<uint, TaskCompletionSource<HsmsMessage>>(systemBytes, tcs));

    public bool TryComplete(HsmsMessage reply)
        => _pending.TryRemove(reply.Header.SystemBytes, out var tcs) && tcs.TrySetResult(reply);

    public async Task<HsmsMessage> AwaitReplyAsync(
        uint systemBytes,
        TaskCompletionSource<HsmsMessage> tcs,
        byte stream,
        byte function,
        CancellationToken ct)
    {
        CancellationTokenRegistration ctr = ct.CanBeCanceled
            ? ct.Register(
                static state =>
                {
                    var ctx = (CancelState)state!;
                    if (ctx.Pending.TryRemove(new KeyValuePair<uint, TaskCompletionSource<HsmsMessage>>(ctx.SystemBytes, ctx.Tcs)))
                    {
                        ctx.Tcs.TrySetCanceled(ctx.Token);
                    }
                },
                new CancelState(_pending, systemBytes, tcs, ct))
            : default;

        try
        {
            if (_t3Timeout <= TimeSpan.Zero)
            {
                return await tcs.Task.ConfigureAwait(false);
            }

            ITimer timer = _timeProvider.CreateTimer(
                static state => ((TimeoutState)state!).Owner.OnT3Expired((TimeoutState)state),
                new TimeoutState(this, systemBytes, tcs, stream, function, _t3Timeout),
                _t3Timeout,
                Timeout.InfiniteTimeSpan);

            try
            {
                return await tcs.Task.ConfigureAwait(false);
            }
            finally
            {
                await timer.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            await ctr.DisposeAsync().ConfigureAwait(false);
        }
    }

    public void FailAll(string reason)
    {
        foreach (var kvp in _pending)
        {
            if (_pending.TryRemove(kvp.Key, out var tcs))
            {
                tcs.TrySetException(new DeviceDisconnectedException(reason));
            }
        }
    }

    private void OnT3Expired(TimeoutState state)
    {
        if (!_pending.TryRemove(new KeyValuePair<uint, TaskCompletionSource<HsmsMessage>>(state.SystemBytes, state.Tcs)))
        {
            return;
        }

        string cmd = string.Create(CultureInfo.InvariantCulture, $"S{state.Stream}F{state.Function}");
        _onProtocolError(
            Secs1ProtocolErrorKind.T3ReplyTimeout,
            string.Create(
                CultureInfo.InvariantCulture,
                $"SECS-I T3 reply timeout ({state.Timeout.TotalMilliseconds:F0} ms) expired for {cmd}."),
            null);
        state.Tcs.TrySetException(new DeviceTimeoutException(cmd, state.Timeout));
    }

    private sealed record TimeoutState(
        Secs1ReplyTracker Owner,
        uint SystemBytes,
        TaskCompletionSource<HsmsMessage> Tcs,
        byte Stream,
        byte Function,
        TimeSpan Timeout);

    private sealed record CancelState(
        ConcurrentDictionary<uint, TaskCompletionSource<HsmsMessage>> Pending,
        uint SystemBytes,
        TaskCompletionSource<HsmsMessage> Tcs,
        CancellationToken Token);
}
