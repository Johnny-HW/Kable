namespace Kable.S7;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Exceptions;

/// <summary>
/// Thread-safe, deterministic multi-permit gate with fail-fast teardown for S7 MaxAmqCalling throttling.
/// </summary>
internal sealed class S7AmqGate
{
    private readonly object _lock = new();
    private readonly LinkedList<Waiter> _waiters = new();
    private int _available;
    private Exception? _terminalReason;

    public S7AmqGate(int maxPermits)
    {
        if (maxPermits < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxPermits), "AMQ permit count must be at least 1.");
        }

        _available = maxPermits;
    }

    public ValueTask WaitAsync(CancellationToken ct)
    {
        Waiter waiter;
        lock (_lock)
        {
            if (_terminalReason is not null)
            {
                return ValueTask.FromException(_terminalReason);
            }

            if (ct.IsCancellationRequested)
            {
                return ValueTask.FromCanceled(ct);
            }

            if (_available > 0)
            {
                _available--;
                return ValueTask.CompletedTask;
            }

            waiter = new Waiter(this, ct);
            waiter.Node = _waiters.AddLast(waiter);
        }

        waiter.RegisterCancellation();
        return new ValueTask(waiter.Task);
    }

    public void Release()
    {
        Waiter? next = null;
        CancellationTokenRegistration reg = default;

        lock (_lock)
        {
            if (_terminalReason is not null)
            {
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
                _available++;
            }
        }

        if (next is not null)
        {
            Unregister(reg);
            next.TrySetResult(true);
        }
    }

    public void FailAll(Exception reason)
    {
        ArgumentNullException.ThrowIfNull(reason);

        List<WaiterEntry>? drained = null;
        Exception effectiveReason;
        lock (_lock)
        {
            effectiveReason = _terminalReason ??= reason;
            if (_waiters.Count > 0)
            {
                drained = new List<WaiterEntry>(_waiters.Count);
                while (_waiters.First is { } node)
                {
                    _waiters.Remove(node);
                    Waiter waiter = node.Value;
                    waiter.Node = null;
                    drained.Add(new WaiterEntry(waiter, waiter.DetachRegistrationLocked()));
                }
            }
        }

        if (drained is null)
        {
            return;
        }

        foreach (WaiterEntry entry in drained)
        {
            Unregister(entry.Registration);
            entry.Waiter.TrySetException(effectiveReason);
        }
    }

    private bool TryCancelWaiter(Waiter waiter)
    {
        lock (_lock)
        {
            if (waiter.Node is null)
            {
                return false;
            }

            _waiters.Remove(waiter.Node);
            waiter.Node = null;
            _ = waiter.DetachRegistrationLocked();
            return true;
        }
    }

    private static void Unregister(CancellationTokenRegistration reg) => reg.Unregister();

    private readonly record struct WaiterEntry(Waiter Waiter, CancellationTokenRegistration Registration);

    private sealed class Waiter : TaskCompletionSource<bool>
    {
        private readonly S7AmqGate _owner;
        private readonly CancellationToken _ct;
#pragma warning disable IDISP006 // Unregister() is used intentionally instead of Dispose() to avoid blocking on active callbacks.
        private CancellationTokenRegistration _reg;
#pragma warning restore IDISP006
        internal LinkedListNode<Waiter>? Node;

        public Waiter(S7AmqGate owner, CancellationToken ct)
            : base(TaskCreationOptions.RunContinuationsAsynchronously)
        {
            _owner = owner;
            _ct = ct;
        }

        public void RegisterCancellation()
        {
            if (!_ct.CanBeCanceled)
            {
                return;
            }

#pragma warning disable IDISP001, IDISP003 // Registration lifetime is managed deterministically via Unregister().
            CancellationTokenRegistration reg = _ct.UnsafeRegister(static s => ((Waiter)s!).OnCanceled(), this);
            bool unregisterNow;
            lock (_owner._lock)
            {
                if (Node is null || _owner._terminalReason is not null)
                {
                    unregisterNow = true;
                }
                else
                {
                    _reg = reg;
                    unregisterNow = false;
                }
            }
#pragma warning restore IDISP001, IDISP003

            if (unregisterNow)
            {
                Unregister(reg);
            }
        }

        public CancellationTokenRegistration DetachRegistrationLocked()
        {
#pragma warning disable IDISP003
            CancellationTokenRegistration reg = _reg;
            _reg = default;
            return reg;
#pragma warning restore IDISP003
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
