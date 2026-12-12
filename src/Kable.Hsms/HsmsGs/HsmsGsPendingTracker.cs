namespace Kable.Hsms.HsmsGs;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Exceptions;
using Kable.Hsms.Protocol;

internal sealed class HsmsGsPendingTracker
{
    private readonly ConcurrentDictionary<uint, TaskCompletionSource<HsmsMessage>> _pending = new();

    public TaskCompletionSource<HsmsMessage> Register(uint systemBytes)
    {
        var tcs = new TaskCompletionSource<HsmsMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_pending.TryAdd(systemBytes, tcs))
        {
            throw new InvalidOperationException("Duplicate HSMS-GS SystemBytes allocation.");
        }

        return tcs;
    }

    public void Remove(uint systemBytes, TaskCompletionSource<HsmsMessage> tcs)
        => _pending.TryRemove(new KeyValuePair<uint, TaskCompletionSource<HsmsMessage>>(systemBytes, tcs));

    public bool TryComplete(HsmsMessage reply)
        => _pending.TryRemove(reply.Header.SystemBytes, out var tcs) && tcs.TrySetResult(reply);

    public bool TryFail(uint systemBytes, Exception exception)
        => _pending.TryRemove(systemBytes, out var tcs) && tcs.TrySetException(exception);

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

    public async Task<HsmsMessage> AwaitWithTimeoutAsync(
        uint systemBytes,
        TaskCompletionSource<HsmsMessage> tcs,
        TimeSpan timeout,
        string command,
        TimeProvider timeProvider,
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
            if (timeout <= TimeSpan.Zero)
            {
                return await tcs.Task.ConfigureAwait(false);
            }

            ITimer timer = timeProvider.CreateTimer(
                static state =>
                {
                    var ctx = (TimeoutState)state!;
                    if (ctx.Pending.TryRemove(new KeyValuePair<uint, TaskCompletionSource<HsmsMessage>>(ctx.SystemBytes, ctx.Tcs)))
                    {
                        ctx.Tcs.TrySetException(new DeviceTimeoutException(ctx.Command, ctx.Timeout));
                    }
                },
                new TimeoutState(_pending, systemBytes, tcs, command, timeout),
                timeout,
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

    private sealed record TimeoutState(
        ConcurrentDictionary<uint, TaskCompletionSource<HsmsMessage>> Pending,
        uint SystemBytes,
        TaskCompletionSource<HsmsMessage> Tcs,
        string Command,
        TimeSpan Timeout);

    private sealed record CancelState(
        ConcurrentDictionary<uint, TaskCompletionSource<HsmsMessage>> Pending,
        uint SystemBytes,
        TaskCompletionSource<HsmsMessage> Tcs,
        CancellationToken Token);
}
