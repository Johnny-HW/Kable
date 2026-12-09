namespace Kable.Engine.Messaging;

using System;
using System.Threading;

internal enum FifoSlotOutcome
{
    Pending,
    Completed,
    TimedOut,
    CallerCanceled,
    Faulted
}

/// <summary>Reusable zero-allocation single-flight FIFO request slot with generation-safe timeout and cancellation.</summary>
internal sealed class FifoRequestSlot<TMessage> : RequestSlotBase<TMessage>
{
    private readonly Action? _onAbort;
    private bool _abortAsyncOnCancel;

    public FifoRequestSlot(TimeProvider? timeProvider = null, Action? onAbort = null) : base(timeProvider)
    {
        _onAbort = onAbort;
    }

    protected override string SlotName => nameof(FifoRequestSlot<TMessage>);
    protected override string InactiveMessage => "FifoRequestSlot is not active. Call Begin() before WaitAsync().";
    protected override string UnendedMessage => "Previous FIFO slot request was not ended. Call End() before Begin().";
    protected override string TimeoutMessage => "FIFO request timed out.";

    public void Begin(TimeSpan timeout, CancellationToken callerCt = default, bool abortAsyncOnCancel = false)
    {
        ValidateTimeout(timeout);
        lock (_lock)
        {
            BeginLocked(timeout, callerCt);
            _abortAsyncOnCancel = abortAsyncOnCancel;
        }
    }

    protected override void OnEndLocked() => _abortAsyncOnCancel = false;

    protected override bool ShouldNotifyAbortLocked() => _abortAsyncOnCancel && _onAbort is not null;

    protected override void NotifyAbortAfterUnlock()
    {
#if NET8_0_OR_GREATER
        ThreadPool.UnsafeQueueUserWorkItem(static a => a(), _onAbort!, preferLocal: false);
#else
        ThreadPool.QueueUserWorkItem(static s => ((Action)s!)(), _onAbort);
#endif
    }
}
