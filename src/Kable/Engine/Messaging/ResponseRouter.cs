namespace Kable.Engine.Messaging;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Codecs;
using Kable.Exceptions;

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
    private readonly INumericCorrelationCodec<TMessage>? _numericCodec;
    private readonly SemaphoreSlim _fifo = new(1, 1);
    private readonly ConcurrentDictionary<string, CidReservation<TMessage>> _pending = new();
    private readonly ConcurrentDictionary<ulong, CidReservation<TMessage>> _pendingNumeric = new();
    private readonly FifoRequestSlot<TMessage> _fifoSlot;
    private readonly CidSlotPool<TMessage> _cidPool;
    private Exception? _terminalReason;
    private int _disposed;

    internal ResponseRouter(IProtocolCodec<TMessage> codec, TimeProvider? timeProvider = null, Action? onFifoAbort = null)
    {
        _codec = codec;
        _numericCodec = codec as INumericCorrelationCodec<TMessage>;
        _fifoSlot = new FifoRequestSlot<TMessage>(timeProvider, onFifoAbort);
        _cidPool = new CidSlotPool<TMessage>(timeProvider);
    }

    internal bool TryExtractNumericKey(TMessage message, out ulong key)
    {
        if (_numericCodec != null)
        {
            return _numericCodec.TryExtractCorrelationKey(message, out key);
        }

        key = 0;
        return false;
    }

    internal bool TryAcquireFifoFast()
    {
        if (Volatile.Read(ref _disposed) != 0) throw new DeviceDisconnectedException("Session has been disposed.");
        try { return _fifo.Wait(0); }
        catch (ObjectDisposedException ex) { throw new DeviceDisconnectedException("Session has been disposed.", ex); }
    }

    internal async Task WaitForFifoAsync(CancellationToken ct)
    {
        if (Volatile.Read(ref _disposed) != 0) throw new DeviceDisconnectedException("Session has been disposed.");
        try { await _fifo.WaitAsync(ct).ConfigureAwait(false); }
        catch (ObjectDisposedException ex) { throw new DeviceDisconnectedException("Session has been disposed.", ex); }
    }

    internal FifoRequestSlot<TMessage> BeginFifo(TimeSpan timeout, CancellationToken callerCt, bool abortAsyncOnCancel = false)
    {
        if (Volatile.Read(ref _disposed) != 0) throw new DeviceDisconnectedException("Session has been disposed.");
        try
        {
            _fifoSlot.Begin(timeout, callerCt, abortAsyncOnCancel);
        }
        catch (ObjectDisposedException ex)
        {
            throw new DeviceDisconnectedException("Session has been disposed.", ex);
        }
        var reason = Volatile.Read(ref _terminalReason);
        if (reason != null) _fifoSlot.TryFail(reason);
        return _fifoSlot;
    }

    internal FifoSlotOutcome EndFifo()
    {
        var outcome = _fifoSlot.End();
        if (Volatile.Read(ref _disposed) == 0)
        {
            try { _fifo.Release(); }
            catch (ObjectDisposedException) { /* Concurrent DisposeAsync tore down the router while unwinding. */ }
        }
        return outcome;
    }

    internal FifoSlotOutcome FifoOutcome => _fifoSlot.Outcome;

    internal CidReservation<TMessage> ReserveCid(string cid, TimeSpan timeout, CancellationToken callerCt) =>
        ReserveCore(_pending, cid, timeout, callerCt);

    internal FifoSlotOutcome ReleaseCid(string cid, CidReservation<TMessage> owner) =>
        ReleaseCore(_pending, cid, owner);

    internal CidReservation<TMessage> ReserveNumericCid(ulong key, TimeSpan timeout, CancellationToken callerCt) =>
        ReserveCore(_pendingNumeric, key, timeout, callerCt);

    internal FifoSlotOutcome ReleaseNumericCid(ulong key, CidReservation<TMessage> owner) =>
        ReleaseCore(_pendingNumeric, key, owner);

    private CidReservation<TMessage> ReserveCore<TKey>(
        ConcurrentDictionary<TKey, CidReservation<TMessage>> pending,
        TKey key,
        TimeSpan timeout,
        CancellationToken callerCt)
        where TKey : notnull
    {
        var slot = _cidPool.Rent(timeout, callerCt);
        var reservation = new CidReservation<TMessage>(slot, slot.Generation);
        if (!pending.TryAdd(key, reservation))
        {
            if (slot.TryEndAndClaimReturn(reservation.Generation))
            {
                _cidPool.Return(slot);
            }

            throw new InvalidOperationException($"Duplicate in-flight Correlation ID '{key}' detected.");
        }

        var reason = Volatile.Read(ref _terminalReason);
        if (reason != null)
        {
            slot.TryFail(reason);
        }

        return reservation;
    }

    private FifoSlotOutcome ReleaseCore<TKey>(
        ConcurrentDictionary<TKey, CidReservation<TMessage>> pending,
        TKey key,
        CidReservation<TMessage> owner)
        where TKey : notnull
    {
        ((ICollection<KeyValuePair<TKey, CidReservation<TMessage>>>)pending)
            .Remove(new KeyValuePair<TKey, CidReservation<TMessage>>(key, owner));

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
            if (_numericCodec != null && _numericCodec.TryExtractCorrelationKey(message, out ulong key))
            {
                return _pendingNumeric.TryRemove(key, out var numericReservation)
                    && numericReservation.Slot.TrySetResult(message);
            }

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
        foreach (var kv in _pendingNumeric) kv.Value.Slot.TryFail(reason);
        _pendingNumeric.Clear();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _fifoSlot.Dispose();
        _cidPool.Dispose();
        _fifo.Dispose();
    }
}
