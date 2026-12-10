namespace Kable.Engine.Messaging;

using System;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using System.Threading.Tasks.Sources;
using Kable.Engine.Outbound;

/// <summary>Shared zero-allocation request slot base with generation-safe timeout and cancellation.</summary>
internal abstract class RequestSlotBase<TMessage> : IValueTaskSource<TMessage>, IOutboundCancellationSource, IOutboundFailureSink, IDisposable
{
    private const double MaxTimeoutMilliseconds = uint.MaxValue - 1;

    protected readonly object _lock = new();
    private readonly TimeProvider _timeProvider;
    private readonly ITimer _timer;

    private ManualResetValueTaskSourceCore<TMessage> _core;
    private CancellationTokenRegistration _ctRegistration;
    private CancellationToken _callerCt;
    private TimeSpan _timeout;
    private long _startTimestamp;
    protected long _generation;
    private int _outcome;
    private int _sent;
    private bool _hasDeadline;
    private bool _active;
    private bool _coreActive;
    private bool _disposed;

    protected RequestSlotBase(TimeProvider? timeProvider)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        _core.RunContinuationsAsynchronously = true;
        _timer = _timeProvider.CreateTimer(
            static s => ((RequestSlotBase<TMessage>)s!).OnTimerFired(),
            this,
            Timeout.InfiniteTimeSpan,
            Timeout.InfiniteTimeSpan);
    }

    protected abstract string SlotName { get; }
    protected abstract string InactiveMessage { get; }
    protected abstract string UnendedMessage { get; }
    protected abstract string TimeoutMessage { get; }

    public FifoSlotOutcome Outcome => (FifoSlotOutcome)Volatile.Read(ref _outcome);
    public bool IsCanceled => Outcome == FifoSlotOutcome.CallerCanceled;
    public bool IsTimedOut => Outcome == FifoSlotOutcome.TimedOut;
    bool IOutboundCancellationSource.IsCanceled => Outcome is FifoSlotOutcome.CallerCanceled or FifoSlotOutcome.TimedOut;
    public bool IsSent => Volatile.Read(ref _sent) != 0;

    public void MarkSent() => Volatile.Write(ref _sent, 1);

    public static void ValidateTimeout(TimeSpan timeout)
    {
        if ((timeout < TimeSpan.Zero && timeout != Timeout.InfiniteTimeSpan) ||
            timeout.TotalMilliseconds > MaxTimeoutMilliseconds)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout));
        }
    }

    [SuppressMessage("IDisposableAnalyzers.Correctness", "IDISP003:Dispose previous before re-assigning", Justification = "Previous registration is detached and unregistered in End()/Dispose() outside the lock.")]
    protected void BeginLocked(TimeSpan timeout, CancellationToken callerCt)
    {
        if (_disposed) throw new ObjectDisposedException(SlotName);
        if (_active) throw new InvalidOperationException(UnendedMessage);

        if (_coreActive) { _core.Reset(); _coreActive = false; }

        _generation++;
        _active = true;
        _coreActive = true;
        _callerCt = callerCt;
        Volatile.Write(ref _sent, 0);

        if (callerCt.IsCancellationRequested)
        {
            Volatile.Write(ref _outcome, (int)FifoSlotOutcome.CallerCanceled);
            _hasDeadline = false;
            _timeout = Timeout.InfiniteTimeSpan;
            _core.SetException(new OperationCanceledException(callerCt));
            return;
        }

        Volatile.Write(ref _outcome, (int)FifoSlotOutcome.Pending);
        if (timeout != Timeout.InfiniteTimeSpan)
        {
            _hasDeadline = true;
            _timeout = timeout;
            _startTimestamp = _timeProvider.GetTimestamp();
            _timer.Change(timeout, Timeout.InfiniteTimeSpan);
        }
        else
        {
            _hasDeadline = false;
            _timeout = Timeout.InfiniteTimeSpan;
        }

        if (callerCt.CanBeCanceled && (FifoSlotOutcome)Volatile.Read(ref _outcome) == FifoSlotOutcome.Pending)
        {
#if NET6_0_OR_GREATER
            _ctRegistration = callerCt.UnsafeRegister(static s => ((RequestSlotBase<TMessage>)s!).OnCallerCanceled(), this);
#else
            _ctRegistration = callerCt.Register(static s => ((RequestSlotBase<TMessage>)s!).OnCallerCanceled(), this, useSynchronizationContext: false);
#endif
        }
    }

    public bool TrySetResult(TMessage message)
    {
        lock (_lock)
        {
            if (_disposed || !_active || (FifoSlotOutcome)_outcome != FifoSlotOutcome.Pending) return false;
            DisarmDeadlineLocked(FifoSlotOutcome.Completed);
            _core.SetResult(message);
            return true;
        }
    }

    public bool TryFail(Exception reason)
    {
        if (reason is null) throw new ArgumentNullException(nameof(reason));
        lock (_lock)
        {
            if (_disposed || !_active || (FifoSlotOutcome)_outcome != FifoSlotOutcome.Pending) return false;
            DisarmDeadlineLocked(FifoSlotOutcome.Faulted);
            _core.SetException(reason);
            return true;
        }
    }

    public ValueTask<TMessage> WaitAsync()
    {
        lock (_lock)
        {
            if (_disposed) throw new ObjectDisposedException(SlotName);
            if (!_active) throw new InvalidOperationException(InactiveMessage);
            return new ValueTask<TMessage>(this, _core.Version);
        }
    }

    [SuppressMessage("IDisposableAnalyzers.Correctness", "IDISP003:Dispose previous before re-assigning", Justification = "Registration is copied under lock and unregistered outside the lock to prevent callback deadlocks.")]
    public FifoSlotOutcome End()
    {
        CancellationTokenRegistration reg;
        FifoSlotOutcome observedOutcome;

        lock (_lock)
        {
            observedOutcome = (FifoSlotOutcome)_outcome;
            _active = false;
            _hasDeadline = false;
            _timeout = Timeout.InfiniteTimeSpan;
            _callerCt = default;
            _generation++;
            Volatile.Write(ref _sent, 0);
            OnEndLocked();
            if (!_disposed) _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            reg = _ctRegistration;
            _ctRegistration = default;
            if (_coreActive) { _core.Reset(); _coreActive = false; }
        }

        // Unregister outside the lock on .NET 5+ to avoid blocking on any in-flight callback.
#if NET5_0_OR_GREATER
        reg.Unregister();
#else
        reg.Dispose();
#endif
        return observedOutcome;
    }

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    [SuppressMessage("IDisposableAnalyzers.Correctness", "IDISP003:Dispose previous before re-assigning", Justification = "Registration is copied under lock and disposed outside the lock to prevent callback deadlocks.")]
    protected virtual void Dispose(bool disposing)
    {
        if (!disposing) return;

        CancellationTokenRegistration reg;
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            _active = false;
            _hasDeadline = false;
            _timeout = Timeout.InfiniteTimeSpan;
            _callerCt = default;
            _generation++;
            reg = _ctRegistration;
            _ctRegistration = default;

            if (_coreActive && (FifoSlotOutcome)_outcome == FifoSlotOutcome.Pending)
            {
                Volatile.Write(ref _outcome, (int)FifoSlotOutcome.Faulted);
                _core.SetException(new ObjectDisposedException(SlotName));
            }
        }

        reg.Dispose();
        _timer.Dispose();
    }

    TMessage IValueTaskSource<TMessage>.GetResult(short token) => _core.GetResult(token);
    ValueTaskSourceStatus IValueTaskSource<TMessage>.GetStatus(short token) => _core.GetStatus(token);
    void IValueTaskSource<TMessage>.OnCompleted(Action<object?> continuation, object? state, short token, ValueTaskSourceOnCompletedFlags flags) =>
        _core.OnCompleted(continuation, state, token, flags);

    protected virtual void OnEndLocked() { }
    protected virtual bool ShouldNotifyAbortLocked() => false;
    protected virtual void NotifyAbortAfterUnlock() { }

    private void DisarmDeadlineLocked(FifoSlotOutcome outcome)
    {
        Volatile.Write(ref _outcome, (int)outcome);
        _hasDeadline = false;
        _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    private void OnTimerFired()
    {
        bool notifyAbort = false;
        lock (_lock)
        {
            if (_disposed || !_active || (FifoSlotOutcome)_outcome != FifoSlotOutcome.Pending || !_hasDeadline) return;

            TimeSpan elapsed = _timeProvider.GetElapsedTime(_startTimestamp);
            if (elapsed < _timeout)
            {
                // A stale callback from a prior generation or an early OS tick cannot expire the active deadline.
                TimeSpan remaining = _timeout - elapsed;
                if (ReferenceEquals(_timeProvider, TimeProvider.System) && remaining < TimeSpan.FromMilliseconds(1))
                    remaining = TimeSpan.FromMilliseconds(1);

                _timer.Change(remaining, Timeout.InfiniteTimeSpan);
                return;
            }

            Volatile.Write(ref _outcome, (int)FifoSlotOutcome.TimedOut);
            _hasDeadline = false;
            _core.SetException(new TimeoutException(TimeoutMessage));
            notifyAbort = ShouldNotifyAbortLocked();
        }

        if (notifyAbort) NotifyAbortAfterUnlock();
    }

    private void OnCallerCanceled()
    {
        bool notifyAbort = false;
        lock (_lock)
        {
            if (_disposed || !_active || (FifoSlotOutcome)_outcome != FifoSlotOutcome.Pending || !_callerCt.IsCancellationRequested) return;

            DisarmDeadlineLocked(FifoSlotOutcome.CallerCanceled);
            _core.SetException(new OperationCanceledException(_callerCt));
            notifyAbort = ShouldNotifyAbortLocked();
        }

        if (notifyAbort) NotifyAbortAfterUnlock();
    }
}
