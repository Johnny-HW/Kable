namespace Kable.Testing.Faults;

using System;
using System.IO.Pipelines;
using System.Threading;
using System.Threading.Tasks;

public sealed class LateReplyFaultPlan : IFaultPlan
{
    private readonly TimeSpan _delay;
    private readonly bool _deliverAfterDelay;
    private readonly int _triggerOnWrite;
    private readonly bool _applyToAllWrites;
    private readonly FaultDirection _targetDirection;
    private readonly TimeProvider _timeProvider;
    private int _writeIndex;
    private int _delayedCount;
    private int _deliveredLateCount;
    private int _canceledBeforeDeliveryCount;

    public LateReplyFaultPlan(
        TimeSpan delay,
        bool deliverAfterDelay = true,
        int triggerOnWrite = 1,
        bool applyToAllWrites = false,
        FaultDirection targetDirection = FaultDirection.Inbound,
        TimeProvider? timeProvider = null)
    {
        if (delay < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(delay), "Delay cannot be negative.");
        }

        if (triggerOnWrite < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(triggerOnWrite), "Trigger index must be 1-based.");
        }

        _delay = delay;
        _deliverAfterDelay = deliverAfterDelay;
        _triggerOnWrite = triggerOnWrite;
        _applyToAllWrites = applyToAllWrites;
        _targetDirection = targetDirection;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public int DelayedCount => Volatile.Read(ref _delayedCount);
    public int DeliveredLateCount => Volatile.Read(ref _deliveredLateCount);
    public int CanceledBeforeDeliveryCount => Volatile.Read(ref _canceledBeforeDeliveryCount);

    public async ValueTask OnBytesAsync(
        FaultDirection direction,
        ReadOnlyMemory<byte> payload,
        PipeWriter destination,
        FaultForwardDelegate next,
        CancellationToken ct)
    {
        if (payload.IsEmpty || direction != _targetDirection)
        {
            await next(payload, ct);
            return;
        }

        int currentIndex = Interlocked.Increment(ref _writeIndex);
        if (!_applyToAllWrites && currentIndex != _triggerOnWrite)
        {
            await next(payload, ct);
            return;
        }

        Interlocked.Increment(ref _delayedCount);
        try
        {
            await Task.Delay(_delay, _timeProvider, ct);
        }
        catch (OperationCanceledException)
        {
            Interlocked.Increment(ref _canceledBeforeDeliveryCount);
            throw;
        }

        if (_deliverAfterDelay)
        {
            Interlocked.Increment(ref _deliveredLateCount);
            await next(payload, ct);
        }
    }

    public ValueTask OnCompleteAsync(
        FaultDirection direction,
        PipeWriter destination,
        CancellationToken ct) => ValueTask.CompletedTask;
}
