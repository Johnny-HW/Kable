namespace Kable.Engine.Messaging;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Codecs;

internal readonly struct CidReservation<TMessage> : IEquatable<CidReservation<TMessage>>
{
    public CidReservation(CidRequestSlot<TMessage> slot, long generation)
    {
        Slot = slot;
        Generation = generation;
    }

    public CidRequestSlot<TMessage> Slot { get; }

    public long Generation { get; }

    public bool Equals(CidReservation<TMessage> other) =>
        ReferenceEquals(Slot, other.Slot) && Generation == other.Generation;

    public override bool Equals(object? obj) => obj is CidReservation<TMessage> other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            return ((Slot?.GetHashCode() ?? 0) * 397) ^ Generation.GetHashCode();
        }
    }

    public static bool operator ==(CidReservation<TMessage> left, CidReservation<TMessage> right) => left.Equals(right);

    public static bool operator !=(CidReservation<TMessage> left, CidReservation<TMessage> right) => !left.Equals(right);
}

/// <summary>Owns request reservations and reply matching, independently of transport and stream delivery.</summary>
internal sealed class ResponseRouter<TMessage> : IDisposable
{
    private readonly IProtocolCodec<TMessage> _codec;
    private readonly SemaphoreSlim _fifo = new(1, 1);
    private readonly ConcurrentDictionary<string, CidReservation<TMessage>> _pending = new();
    private readonly FifoRequestSlot<TMessage> _fifoSlot;
    private readonly CidSlotPool<TMessage> _cidPool;
    private Exception? _terminalReason;

    internal ResponseRouter(IProtocolCodec<TMessage> codec, TimeProvider? timeProvider = null, Action? onFifoAbort = null)
    {
        _codec = codec;
        _fifoSlot = new FifoRequestSlot<TMessage>(timeProvider, onFifoAbort);
        _cidPool = new CidSlotPool<TMessage>(timeProvider);
    }

    internal bool TryAcquireFifoFast() => _fifo.Wait(0);

    internal Task WaitForFifoAsync(CancellationToken ct) => _fifo.WaitAsync(ct);

    internal FifoRequestSlot<TMessage> BeginFifo(TimeSpan timeout, CancellationToken callerCt, bool abortAsyncOnCancel = false)
    {
        _fifoSlot.Begin(timeout, callerCt, abortAsyncOnCancel);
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

    internal CidReservation<TMessage> ReserveCid(string cid, TimeSpan timeout, CancellationToken callerCt)
    {
        var slot = _cidPool.Rent(timeout, callerCt);
        var reservation = new CidReservation<TMessage>(slot, slot.Generation);
        if (!_pending.TryAdd(cid, reservation))
        {
            if (slot.TryEndAndClaimReturn(reservation.Generation))
            {
                _cidPool.Return(slot);
            }

            throw new InvalidOperationException($"Duplicate in-flight Correlation ID '{cid}' detected.");
        }

        var reason = Volatile.Read(ref _terminalReason);
        if (reason != null)
        {
            slot.TryFail(reason);
        }

        return reservation;
    }

    internal FifoSlotOutcome ReleaseCid(string cid, CidReservation<TMessage> owner)
    {
        ((ICollection<KeyValuePair<string, CidReservation<TMessage>>>)_pending)
            .Remove(new KeyValuePair<string, CidReservation<TMessage>>(cid, owner));

        if (owner.Slot.TryEndAndClaimReturn(owner.Generation))
        {
            return _cidPool.Return(owner.Slot);
        }

        return owner.Slot.Outcome;
    }

    internal bool TryRoute(TMessage message)
    {
        if (_codec.SupportsCorrelationId)
        {
            var cid = _codec.ExtractCorrelationId(message);
            return cid != null && _pending.TryRemove(cid, out var reservation) && reservation.Slot.TrySetResult(message);
        }

        return _fifoSlot.TrySetResult(message);
    }

    internal void FailAll(Exception reason)
    {
        Interlocked.CompareExchange(ref _terminalReason, reason, null);
        _fifoSlot.TryFail(reason);
        foreach (var kv in _pending) kv.Value.Slot.TryFail(reason);
        _pending.Clear();
    }

    public void Dispose()
    {
        _fifoSlot.Dispose();
        _cidPool.Dispose();
        _fifo.Dispose();
    }
}
