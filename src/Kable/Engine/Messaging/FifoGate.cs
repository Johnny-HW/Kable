namespace Kable.Engine.Messaging;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Exceptions;

/// <summary>
/// Thread-safe, deterministic single-permit FIFO gate with cancellation and fail-fast teardown semantics.
/// </summary>
internal sealed class FifoGate : IDisposable
{
    private readonly object _lock = new();
    private readonly LinkedList<Waiter> _waiters = new();
    private Exception? _terminalReason;
    private bool _held;
    private bool _disposed;

    public bool TryAcquireFast()
    {
        lock (_lock)
        {
            if (_disposed || _terminalReason != null) throw CreateClosedExceptionLocked();
            if (_held) return false;
            _held = true;
            return true;
        }
    }

    public Task WaitAsync(CancellationToken ct)
    {
        Waiter waiter;
        lock (_lock)
        {
            if (_disposed || _terminalReason != null) return Task.FromException(CreateClosedExceptionLocked());
            if (ct.IsCancellationRequested) return Task.FromCanceled(ct);
            if (!_held)
            {
                _held = true;
                return Task.CompletedTask;
            }

            waiter = new Waiter(this, ct);
            waiter.Node = _waiters.AddLast(waiter);
        }

        waiter.RegisterCancellation();
        return waiter.Task;
    }

    public void Release()
    {
        Waiter? next = null;
        CancellationTokenRegistration reg = default;

        lock (_lock)
        {
            if (!_held) return;
            if (_disposed || _terminalReason != null)
            {
                _held = false;
                return;
            }

            if (_waiters.First is { } node)
            {
                _waiters.Remove(node);
                next = node.Value;
                next.Node = null;
                reg = next.DetachRegistrationLocked();
            }
            else
            {
                _held = false;
            }
        }

        if (next != null)
        {
            Unregister(reg);
            next.TrySetResult(true);
        }
    }

    public void FailAll(Exception reason)
    {
        if (reason is null) throw new ArgumentNullException(nameof(reason));

        List<WaiterEntry>? drained;
        Exception effectiveReason;
        lock (_lock)
        {
            effectiveReason = _terminalReason ??= reason;
            drained = DrainWaitersLocked();
        }

        CompleteDrainedWaiters(drained, effectiveReason);
    }

    public void Dispose()
    {
        List<WaiterEntry>? drained;
        Exception effectiveReason;
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            effectiveReason = _terminalReason ??= new DeviceDisconnectedException("Session has been disposed.");
            drained = DrainWaitersLocked();
        }

        CompleteDrainedWaiters(drained, effectiveReason);
    }

    private Exception CreateClosedExceptionLocked()
        => _terminalReason ?? new DeviceDisconnectedException("Session has been disposed.");

    private List<WaiterEntry>? DrainWaitersLocked()
    {
        if (_waiters.Count == 0) return null;

        var drained = new List<WaiterEntry>(_waiters.Count);
        while (_waiters.First is { } node)
        {
            _waiters.Remove(node);
            var waiter = node.Value;
            waiter.Node = null;
            drained.Add(new WaiterEntry(waiter, waiter.DetachRegistrationLocked()));
        }

        return drained;
    }

    private static void CompleteDrainedWaiters(List<WaiterEntry>? drained, Exception reason)
    {
        if (drained == null) return;
        foreach (var entry in drained)
        {
            Unregister(entry.Registration);
            entry.Waiter.TrySetException(reason);
        }
    }

    private bool TryCancelWaiter(Waiter waiter)
    {
        lock (_lock)
        {
            if (waiter.Node == null) return false;
            _waiters.Remove(waiter.Node);
            waiter.Node = null;
            _ = waiter.DetachRegistrationLocked();
            return true;
        }
    }

    private static void Unregister(CancellationTokenRegistration reg)
    {
#if NET5_0_OR_GREATER
        reg.Unregister();
#else
        reg.Dispose();
#endif
    }

    private readonly struct WaiterEntry
    {
        public WaiterEntry(Waiter waiter, CancellationTokenRegistration registration)
        {
            Waiter = waiter;
            Registration = registration;
        }

        public Waiter Waiter { get; }
        public CancellationTokenRegistration Registration { get; }
    }

    private sealed class Waiter : TaskCompletionSource<bool>
    {
        private readonly FifoGate _owner;
        private readonly CancellationToken _ct;
        private CancellationTokenRegistration _reg;
        internal LinkedListNode<Waiter>? Node;

        public Waiter(FifoGate owner, CancellationToken ct)
            : base(TaskCreationOptions.RunContinuationsAsynchronously)
        {
            _owner = owner;
            _ct = ct;
        }

        public void RegisterCancellation()
        {
            if (!_ct.CanBeCanceled) return;

#if NET6_0_OR_GREATER
            var reg = _ct.UnsafeRegister(static s => ((Waiter)s!).OnCanceled(), this);
#else
            var reg = _ct.Register(static s => ((Waiter)s!).OnCanceled(), this, useSynchronizationContext: false);
#endif
            bool unregisterNow;
            lock (_owner._lock)
            {
                if (Node == null || _owner._disposed || _owner._terminalReason != null)
                {
                    unregisterNow = true;
                }
                else
                {
                    _reg = reg;
                    unregisterNow = false;
                }
            }

            if (unregisterNow) Unregister(reg);
        }

        public CancellationTokenRegistration DetachRegistrationLocked()
        {
            var reg = _reg;
            _reg = default;
            return reg;
        }

        private void OnCanceled()
        {
            if (_owner.TryCancelWaiter(this))
            {
                TrySetCanceled(_ct);
            }
        }
    }
}
