namespace Kable.Engine.Messaging;

using System;
using System.Threading;

/// <summary>
/// Poolable, zero-allocation CID-matched request slot with generation-safe timeout and cancellation.
/// Unlike <see cref="FifoRequestSlot{TMessage}"/>, timeouts and cancellations only complete this slot
/// and never abort the underlying transport session.
/// </summary>
internal sealed class CidRequestSlot<TMessage> : RequestSlotBase<TMessage>
{
    private long _returnedGeneration = -1;

    public CidRequestSlot(TimeProvider? timeProvider = null) : base(timeProvider)
    {
    }

    protected override string SlotName => nameof(CidRequestSlot<TMessage>);
    protected override string InactiveMessage => "CidRequestSlot is not active. Call Begin() before WaitAsync().";
    protected override string UnendedMessage => "Previous CID slot request was not ended. Call End() before Begin().";
    protected override string TimeoutMessage => "CID request timed out.";

    public long Generation { get { lock (_lock) return _generation; } }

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

    public void Begin(TimeSpan timeout, CancellationToken callerCt = default)
    {
        ValidateTimeout(timeout);
        lock (_lock)
        {
            BeginLocked(timeout, callerCt);
        }
    }
}
