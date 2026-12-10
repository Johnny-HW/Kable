namespace Kable.Engine.Messaging;

using System;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Threading;

/// <summary>
/// Bounded, thread-safe object pool of <see cref="CidRequestSlot{TMessage}"/> instances.
/// </summary>
internal sealed class CidSlotPool<TMessage> : IDisposable
{
    private const int MaxPoolSize = 64;

    private readonly ConcurrentStack<CidRequestSlot<TMessage>> _pool = new();
    private readonly TimeProvider _timeProvider;
    private int _poolCount;
    private int _disposed;

    public CidSlotPool(TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    internal int PoolCount => _pool.Count;

    public CidRequestSlot<TMessage> Rent(TimeSpan timeout, CancellationToken callerCt = default)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            throw new ObjectDisposedException(nameof(CidSlotPool<TMessage>));
        }

        CidRequestSlot<TMessage> slot;
        if (_pool.TryPop(out CidRequestSlot<TMessage>? pooled))
        {
            Interlocked.Decrement(ref _poolCount);
            slot = pooled;
        }
        else
        {
            slot = new CidRequestSlot<TMessage>(_timeProvider);
        }

        try
        {
            slot.Begin(timeout, callerCt);
            return slot;
        }
        catch
        {
            slot.Dispose();
            throw;
        }
    }

    [SuppressMessage("IDisposableAnalyzers.Correctness", "IDISP007:Don't dispose injected", Justification = "CidSlotPool owns pooled CidRequestSlot instances and disposes excess or post-teardown slots on Return.")]
    public FifoSlotOutcome Return(CidRequestSlot<TMessage> slot)
    {
        if (slot is null) throw new ArgumentNullException(nameof(slot));

        FifoSlotOutcome outcome = slot.End();

        if (Volatile.Read(ref _disposed) == 0)
        {
            if (Interlocked.Increment(ref _poolCount) <= MaxPoolSize)
            {
                _pool.Push(slot);
                if (Volatile.Read(ref _disposed) != 0)
                {
                    DrainPool();
                }

                return outcome;
            }

            Interlocked.Decrement(ref _poolCount);
        }

        slot.Dispose();
        return outcome;
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref _disposed, 1);
        DrainPool();
    }

    private void DrainPool()
    {
        while (_pool.TryPop(out CidRequestSlot<TMessage>? slot))
        {
            Interlocked.Decrement(ref _poolCount);
            slot.Dispose();
        }
    }
}
