namespace Kable.Engine.Messaging;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Codecs;

/// <summary>Owns request reservations and reply matching, independently of transport and stream delivery.</summary>
internal sealed class ResponseRouter<TMessage> : IDisposable
{
    private readonly IProtocolCodec<TMessage> _codec;
    private readonly SemaphoreSlim _fifo = new(1, 1);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<TMessage>> _pending = new();
    private readonly FifoRequestSlot<TMessage> _fifoSlot;
    private Exception? _terminalReason;

    internal ResponseRouter(IProtocolCodec<TMessage> codec, TimeProvider? timeProvider = null, Action? onFifoAbort = null)
    {
        _codec = codec;
        _fifoSlot = new FifoRequestSlot<TMessage>(timeProvider, onFifoAbort);
    }

    internal bool TryAcquireFifoFast() => _fifo.Wait(0);
    internal Task WaitForFifoAsync(CancellationToken ct) => _fifo.WaitAsync(ct);

    internal FifoRequestSlot<TMessage> BeginFifo(TimeSpan timeout, CancellationToken callerCt)
    {
        _fifoSlot.Begin(timeout, callerCt);
        var reason = Volatile.Read(ref _terminalReason);
        if (reason != null) _fifoSlot.TryFail(reason);
        return _fifoSlot;
    }

    internal FifoSlotOutcome EndFifo()
    {
        var outcome = _fifoSlot.End();
        _fifo.Release();
        return outcome;
    }

    internal FifoSlotOutcome FifoOutcome => _fifoSlot.Outcome;

    internal TaskCompletionSource<TMessage> Reserve(string cid)
    {
        var reservation = NewReservation();
        if (!_pending.TryAdd(cid, reservation))
            throw new InvalidOperationException($"Duplicate in-flight Correlation ID '{cid}' detected.");
        var reason = Volatile.Read(ref _terminalReason);
        if (reason != null) { Release(cid, reservation); reservation.TrySetException(reason); }
        return reservation;
    }
    internal void Release(string cid, TaskCompletionSource<TMessage> owner) =>
        ((ICollection<KeyValuePair<string, TaskCompletionSource<TMessage>>>)_pending)
            .Remove(new KeyValuePair<string, TaskCompletionSource<TMessage>>(cid, owner));

    internal bool TryRoute(TMessage message)
    {
        if (_codec.SupportsCorrelationId)
        {
            var cid = _codec.ExtractCorrelationId(message);
            return cid != null && _pending.TryRemove(cid, out var reservation) && reservation.TrySetResult(message);
        }
        return _fifoSlot.TrySetResult(message);
    }
    internal void FailAll(Exception reason)
    {
        Interlocked.CompareExchange(ref _terminalReason, reason, null);
        _fifoSlot.TryFail(reason);
        foreach (var reservation in _pending) reservation.Value.TrySetException(reason);
        _pending.Clear();
    }
    private static TaskCompletionSource<TMessage> NewReservation() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    public void Dispose()
    {
        _fifoSlot.Dispose();
        _fifo.Dispose();
    }
}
