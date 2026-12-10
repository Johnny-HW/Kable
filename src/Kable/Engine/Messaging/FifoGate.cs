namespace Kable.Engine.Messaging;

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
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

    [SuppressMessage("IDisposableAnalyzers.Correctness", "IDISP001:Dispose created", Justification = "Waiter is stored in _waiters and disposed by Release(), CompleteDrainedWaiters(), or TryCancelWaiter().")]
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

    [SuppressMessage("IDisposableAnalyzers.Correctness", "IDISP007:Don't dispose injected", Justification = "FifoGate owns queued Waiter instances and disposes them upon release.")]
    public void Release()
    {
        Waiter? next = null;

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
            }
            else
            {
                _held = false;
            }
        }

        if (next != null)
        {
            next.TrySetResult(true);
            next.Dispose();
        }
    }

    public void FailAll(Exception reason)
    {
        if (reason is null) throw new ArgumentNullException(nameof(reason));

        List<Waiter>? drained;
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
        List<Waiter>? drained;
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

    private List<Waiter>? DrainWaitersLocked()
    {
        if (_waiters.Count == 0) return null;

        var drained = new List<Waiter>(_waiters.Count);
        while (_waiters.First is { } node)
        {
            _waiters.Remove(node);
            var waiter = node.Value;
            waiter.Node = null;
            drained.Add(waiter);
        }

        return drained;
    }

    [SuppressMessage("IDisposableAnalyzers.Correctness", "IDISP007:Don't dispose injected", Justification = "FifoGate owns pooled/queued Waiter instances and disposes them when drained.")]
    private static void CompleteDrainedWaiters(List<Waiter>? drained, Exception reason)
    {
        if (drained == null) return;
        foreach (var waiter in drained)
        {
            waiter.TrySetException(reason);
            waiter.Dispose();
        }
    }

    private bool TryCancelWaiter(Waiter waiter)
    {
        lock (_lock)
        {
            if (waiter.Node == null) return false;
            _waiters.Remove(waiter.Node);
            waiter.Node = null;
            return true;
        }
    }

    [SuppressMessage("IDisposableAnalyzers.Correctness", "IDISP007:Don't dispose injected", Justification = "Unregisters or disposes the detached registration outside lock.")]
    private static void Unregister(CancellationTokenRegistration reg)
    {
#if NET5_0_OR_GREATER
        reg.Unregister();
#else
        reg.Dispose();
#endif
    }

    private sealed class Waiter : TaskCompletionSource<bool>, IDisposable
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

        [SuppressMessage("IDisposableAnalyzers.Correctness", "IDISP001:Dispose created", Justification = "Detached in Dispose() and unregistered via Unregister() outside the lock.")]
        [SuppressMessage("IDisposableAnalyzers.Correctness", "IDISP003:Dispose previous before re-assigning", Justification = "Waiter stores registration once under lock and unregisters on Dispose().")]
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

        [SuppressMessage("IDisposableAnalyzers.Correctness", "IDISP003:Dispose previous before re-assigning", Justification = "Registration is copied under lock and unregistered outside the lock.")]
        public void Dispose()
        {
            CancellationTokenRegistration reg;
            lock (_owner._lock)
            {
                reg = _reg;
                _reg = default;
            }
            Unregister(reg);
        }

        private void OnCanceled()
        {
            if (_owner.TryCancelWaiter(this))
            {
                TrySetCanceled(_ct);
                Dispose();
            }
        }
    }
}
