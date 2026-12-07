namespace Kable.Engine.Messaging;

using System;
using System.Threading;
using System.Threading.Tasks;
using System.Threading.Tasks.Sources;
using Kable.Engine.Outbound;

/// <summary>
/// Poolable, zero-allocation CID-matched request slot with generation-safe timeout and cancellation.
/// Unlike <see cref="FifoRequestSlot{TMessage}"/>, timeouts and cancellations only complete this slot
/// and never abort the underlying transport session.
/// </summary>
internal sealed class CidRequestSlot<TMessage> : IValueTaskSource<TMessage>, IOutboundCancellationSource, IOutboundFailureSink, IDisposable
{
    private const double MaxTimeoutMilliseconds = uint.MaxValue - 1;

    private readonly object _lock = new();
    private readonly TimeProvider _timeProvider;
    private readonly ITimer _timer;

    private ManualResetValueTaskSourceCore<TMessage> _core;
    private CancellationTokenRegistration _ctRegistration;
    private CancellationToken _callerCt;
    private TimeSpan _timeout;
    private long _startTimestamp;
    private long _generation;
    private long _returnedGeneration = -1;
    private int _outcome;
    private int _sent;
    private bool _hasDeadline;
    private bool _active;
    private bool _coreActive;
    private bool _disposed;

    public CidRequestSlot(TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        _core.RunContinuationsAsynchronously = true;
        _timer = _timeProvider.CreateTimer(
            static s => ((CidRequestSlot<TMessage>)s!).OnTimerFired(),
            this,
            Timeout.InfiniteTimeSpan,
            Timeout.InfiniteTimeSpan);
    }

    public FifoSlotOutcome Outcome => (FifoSlotOutcome)Volatile.Read(ref _outcome);
    public bool IsCanceled => Outcome == FifoSlotOutcome.CallerCanceled;
    public bool IsTimedOut => Outcome == FifoSlotOutcome.TimedOut;
    bool IOutboundCancellationSource.IsCanceled => Outcome is FifoSlotOutcome.CallerCanceled or FifoSlotOutcome.TimedOut;
    public bool IsSent => Volatile.Read(ref _sent) != 0;
    public long Generation { get { lock (_lock) return _generation; } }

    public void MarkSent() => Volatile.Write(ref _sent, 1);

    public bool TryEndAndClaimReturn(long expectedGeneration)
    {
        lock (_lock)
        {
            if (_generation != expectedGeneration || _returnedGeneration == expectedGeneration)
            {
                return false;
            }

            _returnedGeneration = expectedGeneration;
            return true;
        }
    }

    public static void ValidateTimeout(TimeSpan timeout)
    {
        if ((timeout < TimeSpan.Zero && timeout != Timeout.InfiniteTimeSpan) ||
            timeout.TotalMilliseconds > MaxTimeoutMilliseconds)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout));
        }
    }

    public void Begin(TimeSpan timeout, CancellationToken callerCt = default)
    {
        ValidateTimeout(timeout);

        lock (_lock)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(CidRequestSlot<TMessage>));
            if (_active) throw new InvalidOperationException("Previous CID slot request was not ended. Call End() before Begin().");

            if (_coreActive)
            {
                _core.Reset();
                _coreActive = false;
            }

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
                _ctRegistration = callerCt.UnsafeRegister(
                    static s => ((CidRequestSlot<TMessage>)s!).OnCallerCanceled(),
                    this);
#else
                _ctRegistration = callerCt.Register(
                    static s => ((CidRequestSlot<TMessage>)s!).OnCallerCanceled(),
                    this,
                    useSynchronizationContext: false);
#endif
            }
        }
    }

    public bool TrySetResult(TMessage message)
    {
        lock (_lock)
        {
            if (_disposed || !_active || (FifoSlotOutcome)_outcome != FifoSlotOutcome.Pending) return false;

            Volatile.Write(ref _outcome, (int)FifoSlotOutcome.Completed);
            _hasDeadline = false;
            _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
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

            Volatile.Write(ref _outcome, (int)FifoSlotOutcome.Faulted);
            _hasDeadline = false;
            _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _core.SetException(reason);
            return true;
        }
    }

    public ValueTask<TMessage> WaitAsync()
    {
        lock (_lock)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(CidRequestSlot<TMessage>));
            if (!_active) throw new InvalidOperationException("CidRequestSlot is not active. Call Begin() before WaitAsync().");

            return new ValueTask<TMessage>(this, _core.Version);
        }
    }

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

            if (!_disposed) _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);

            reg = _ctRegistration;
            _ctRegistration = default;

            if (_coreActive)
            {
                _core.Reset();
                _coreActive = false;
            }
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
                _core.SetException(new ObjectDisposedException(nameof(CidRequestSlot<TMessage>)));
            }
        }

        reg.Dispose();
        _timer.Dispose();
    }

    TMessage IValueTaskSource<TMessage>.GetResult(short token) => _core.GetResult(token);
    ValueTaskSourceStatus IValueTaskSource<TMessage>.GetStatus(short token) => _core.GetStatus(token);
    void IValueTaskSource<TMessage>.OnCompleted(Action<object?> continuation, object? state, short token, ValueTaskSourceOnCompletedFlags flags) =>
        _core.OnCompleted(continuation, state, token, flags);

    private void OnTimerFired()
    {
        lock (_lock)
        {
            if (_disposed || !_active || (FifoSlotOutcome)_outcome != FifoSlotOutcome.Pending || !_hasDeadline) return;

            TimeSpan elapsed = _timeProvider.GetElapsedTime(_startTimestamp);
            if (elapsed < _timeout)
            {
                // A stale callback from a prior generation or an early OS tick cannot expire the active deadline.
                TimeSpan remaining = _timeout - elapsed;
                if (ReferenceEquals(_timeProvider, TimeProvider.System) && remaining < TimeSpan.FromMilliseconds(1))
                {
                    remaining = TimeSpan.FromMilliseconds(1);
                }

                _timer.Change(remaining, Timeout.InfiniteTimeSpan);
                return;
            }

            Volatile.Write(ref _outcome, (int)FifoSlotOutcome.TimedOut);
            _hasDeadline = false;
            _core.SetException(new TimeoutException("CID request timed out."));
        }
    }

    private void OnCallerCanceled()
    {
        lock (_lock)
        {
            if (_disposed || !_active || (FifoSlotOutcome)_outcome != FifoSlotOutcome.Pending) return;
            if (!_callerCt.IsCancellationRequested) return;

            Volatile.Write(ref _outcome, (int)FifoSlotOutcome.CallerCanceled);
            _hasDeadline = false;
            _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _core.SetException(new OperationCanceledException(_callerCt));
        }
    }
}
