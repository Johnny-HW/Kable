namespace Kable.Engine.Outbound;

using System;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using System.Threading.Tasks.Sources;

/// <summary>
/// Single-reader, two-lane (unbounded urgent + bounded normal) zero-allocation outbound command queue.
/// </summary>
internal sealed class OutboundQueue<TMessage> : IValueTaskSource<bool>, IDisposable
{
    private const int CompletedBit = unchecked((int)0x8000_0000);
    private const int ActiveEnqueueMask = 0x7FFF_FFFF;

    private readonly ConcurrentQueue<OutboundCommand<TMessage>> _urgentQueue = new();
    private readonly ConcurrentQueue<OutboundCommand<TMessage>> _normalQueue = new();
    private readonly SemaphoreSlim _slots;
    private readonly CancellationTokenSource _completeCts = new();
    private readonly object _waitLock = new();

    private ManualResetValueTaskSourceCore<bool> _waitCore;
    private CancellationTokenRegistration _waitCtReg;
    private CancellationToken _waitCt;
    private Exception? _completionReason;
    private int _enqueueState;
    private int _readerWaitingFlag;
    private bool _hasWaitingReader;
    private int _disposed;

    public OutboundQueue(int capacity = 5000)
    {
        if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        _slots = new SemaphoreSlim(capacity, capacity);
        _waitCore.RunContinuationsAsynchronously = true;
    }

    public bool IsCompleted => (Volatile.Read(ref _enqueueState) & CompletedBit) != 0;

    public ValueTask EnqueueNormalAsync(OutboundCommand<TMessage> cmd, CancellationToken ct = default)
    {
        if (cmd is null) throw new ArgumentNullException(nameof(cmd));
        if (IsCompleted) throw CreateClosedException();
        if (ct.IsCancellationRequested) return new ValueTask(Task.FromCanceled(ct));

        if (TryAcquireSlotFast())
        {
            if (TryCommit(_normalQueue, cmd)) return default;
            ReleaseSlotSafe();
            throw CreateClosedException();
        }

        return EnqueueNormalSlowAsync(cmd, ct);
    }

    public bool TryEnqueueNormal(OutboundCommand<TMessage> cmd)
    {
        if (cmd is null) throw new ArgumentNullException(nameof(cmd));
        if (IsCompleted || !TryAcquireSlotFast()) return false;
        if (TryCommit(_normalQueue, cmd)) return true;

        ReleaseSlotSafe();
        return false;
    }

    private bool TryAcquireSlotFast() => _slots.Wait(0, CancellationToken.None);

    public bool TryEnqueueUrgent(OutboundCommand<TMessage> cmd)
    {
        if (cmd is null) throw new ArgumentNullException(nameof(cmd));
        return TryCommit(_urgentQueue, cmd);
    }

    public bool TryDequeueUrgent(out OutboundCommand<TMessage> cmd)
        => _urgentQueue.TryDequeue(out cmd!);

    public bool TryDequeueNormal(out OutboundCommand<TMessage> cmd)
    {
        if (_normalQueue.TryDequeue(out cmd!)) { ReleaseSlotSafe(); return true; }
        cmd = null!;
        return false;
    }

    public bool TryDequeue(out OutboundCommand<TMessage> cmd)
        => TryDequeueUrgent(out cmd) || TryDequeueNormal(out cmd);

    public ValueTask<bool> WaitToReadAsync(CancellationToken ct = default)
    {
        if (HasItems()) return new ValueTask<bool>(true);
        if (IsCompleted) return new ValueTask<bool>(false);
        if (ct.IsCancellationRequested) return new ValueTask<bool>(Task.FromCanceled<bool>(ct));
        return WaitToReadSlowAsync(ct);
    }

    public void Complete(Exception? reason = null)
    {
        if (reason != null) Interlocked.CompareExchange(ref _completionReason, reason, null);

        int prev = Volatile.Read(ref _enqueueState);
        while ((prev & CompletedBit) == 0)
        {
            int next = Interlocked.CompareExchange(ref _enqueueState, prev | CompletedBit, prev);
            if (next == prev) break;
            prev = next;
        }

        if (Volatile.Read(ref _disposed) == 0)
        {
            try { _completeCts.Cancel(); }
            catch (ObjectDisposedException) { /* Queue disposed concurrently during teardown. */ }
        }
        Thread.MemoryBarrier();
        if (Volatile.Read(ref _readerWaitingFlag) != 0) SignalReader();
    }

    public void DrainAll(Exception reason)
    {
        if (reason is null) throw new ArgumentNullException(nameof(reason));
        Complete(reason);

        // Wait for any enqueuer that entered before CompletedBit to finish pushing.
        SpinWait spin = default;
        while ((Volatile.Read(ref _enqueueState) & ActiveEnqueueMask) != 0) spin.SpinOnce();

        while (_urgentQueue.TryDequeue(out var urgentCmd)) urgentCmd.TrySetException(reason);
        while (_normalQueue.TryDequeue(out var normalCmd)) { ReleaseSlotSafe(); normalCmd.TrySetException(reason); }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Complete();
        _completeCts.Dispose();
        _slots.Dispose();
    }

    ValueTaskSourceStatus IValueTaskSource<bool>.GetStatus(short token) => _waitCore.GetStatus(token);

    void IValueTaskSource<bool>.OnCompleted(Action<object?> continuation, object? state, short token, ValueTaskSourceOnCompletedFlags flags)
        => _waitCore.OnCompleted(continuation, state, token, flags);

    bool IValueTaskSource<bool>.GetResult(short token)
    {
        try { return _waitCore.GetResult(token); }
        finally { _waitCore.Reset(); }
    }

    private async ValueTask EnqueueNormalSlowAsync(OutboundCommand<TMessage> cmd, CancellationToken ct)
    {
        CancellationTokenSource? linkedCts = null;
        try
        {
            CancellationToken waitToken = ct.CanBeCanceled
                ? (linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, _completeCts.Token)).Token
                : _completeCts.Token;

            await _slots.WaitAsync(waitToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            ct.ThrowIfCancellationRequested();
            if (IsCompleted) throw CreateClosedException();
            throw;
        }
        catch (ObjectDisposedException) { throw CreateClosedException(); }
        finally { linkedCts?.Dispose(); }

        if (!TryCommit(_normalQueue, cmd)) { ReleaseSlotSafe(); throw CreateClosedException(); }
    }

    [SuppressMessage("IDisposableAnalyzers.Correctness", "IDISP001:Dispose created", Justification = "Detached in TryTakeWaiter and unregistered via UnregisterRegistration outside the lock.")]
    [SuppressMessage("IDisposableAnalyzers.Correctness", "IDISP003:Dispose previous before re-assigning", Justification = "Registration is stored under lock and unregistered outside the lock.")]
    private ValueTask<bool> WaitToReadSlowAsync(CancellationToken ct)
    {
        CancellationTokenRegistration reg = default;
        bool disposeRegOutsideLock = false;
        short version;

        lock (_waitLock)
        {
            if (_hasWaitingReader) throw new InvalidOperationException("OutboundQueue supports only a single concurrent reader.");
            if (ct.IsCancellationRequested) return new ValueTask<bool>(Task.FromCanceled<bool>(ct));

            // Dekker barrier: publish reader-waiting flag before checking queue/completion state.
            Volatile.Write(ref _readerWaitingFlag, 1);
            Thread.MemoryBarrier();

            if (HasItems()) { Volatile.Write(ref _readerWaitingFlag, 0); return new ValueTask<bool>(true); }
            if (IsCompleted) { Volatile.Write(ref _readerWaitingFlag, 0); return new ValueTask<bool>(false); }

            _hasWaitingReader = true;
            _waitCt = ct;
            version = _waitCore.Version;

            if (ct.CanBeCanceled)
            {
                reg = RegisterCancellation(ct);
                if (_hasWaitingReader) _waitCtReg = reg;
                else disposeRegOutsideLock = true;
            }
        }

        if (disposeRegOutsideLock) UnregisterRegistration(reg);
        return new ValueTask<bool>(this, version);
    }

    [SuppressMessage("IDisposableAnalyzers.Correctness", "IDISP007:Don't dispose injected", Justification = "Unregisters or disposes the detached registration outside lock.")]
    private static void UnregisterRegistration(CancellationTokenRegistration reg)
    {
#if !NETSTANDARD2_0
        reg.Unregister();
#else
        reg.Dispose();
#endif
    }

    private CancellationTokenRegistration RegisterCancellation(CancellationToken ct)
    {
#if NET6_0_OR_GREATER
        return ct.UnsafeRegister(static state => ((OutboundQueue<TMessage>)state!).OnWaitCanceled(), this);
#else
        return ct.Register(static state => ((OutboundQueue<TMessage>)state!).OnWaitCanceled(), this, useSynchronizationContext: false);
#endif
    }

    private void SignalReader()
    {
        if (TryTakeWaiter(requireReady: true, out var reg, out _, out var hasItems))
        { UnregisterRegistration(reg); _waitCore.SetResult(hasItems); }
    }

    private void OnWaitCanceled()
    {
        if (TryTakeWaiter(requireReady: false, out var reg, out var ct, out _))
        { UnregisterRegistration(reg); _waitCore.SetException(new OperationCanceledException(ct)); }
    }

    [SuppressMessage("IDisposableAnalyzers.Correctness", "IDISP003:Dispose previous before re-assigning", Justification = "Registration is copied under lock and unregistered outside the lock.")]
    private bool TryTakeWaiter(bool requireReady, out CancellationTokenRegistration reg, out CancellationToken ct, out bool hasItems)
    {
        lock (_waitLock)
        {
            hasItems = HasItems();
            if (!_hasWaitingReader || (requireReady && !hasItems && !IsCompleted))
            {
                reg = default;
                ct = default;
                return false;
            }

            _hasWaitingReader = false;
            Volatile.Write(ref _readerWaitingFlag, 0);
            reg = _waitCtReg;
            _waitCtReg = default;
            ct = _waitCt;
            _waitCt = default;
            return true;
        }
    }

    private bool TryCommit(ConcurrentQueue<OutboundCommand<TMessage>> queue, OutboundCommand<TMessage> cmd)
    {
        int state = Volatile.Read(ref _enqueueState);
        while (true)
        {
            if ((state & CompletedBit) != 0) return false;
            int next = Interlocked.CompareExchange(ref _enqueueState, state + 1, state);
            if (next == state) break;
            state = next;
        }

        try
        {
            queue.Enqueue(cmd);
            Thread.MemoryBarrier();
            if (Volatile.Read(ref _readerWaitingFlag) != 0) SignalReader();
        }
        finally { Interlocked.Decrement(ref _enqueueState); }
        return true;
    }

    private bool HasItems() => !_urgentQueue.IsEmpty || !_normalQueue.IsEmpty;

    private ChannelClosedException CreateClosedException()
        => Volatile.Read(ref _completionReason) is { } reason ? new ChannelClosedException(reason) : new ChannelClosedException();

    private void ReleaseSlotSafe()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        try { _slots.Release(); }
        catch (ObjectDisposedException) { /* Queue disposed concurrently during teardown. */ }
    }
}
