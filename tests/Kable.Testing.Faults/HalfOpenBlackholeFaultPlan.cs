namespace Kable.Testing.Faults;

using System;
using System.IO;
using System.IO.Pipelines;
using System.Threading;
using System.Threading.Tasks;

public enum HalfOpenFaultMode
{
    SilentBlackhole = 0,
    TcpReset = 1
}

public sealed class HalfOpenBlackholeFaultPlan : IFaultPlan
{
    private readonly HalfOpenFaultMode _mode;
    private readonly FaultDirection _targetDirection;
    private readonly long? _afterBytes;
    private readonly int? _afterFrames;
    private readonly int _midFrameBytes;
    private readonly byte? _frameDelimiter;
    private readonly string _resetReason;
    private readonly object _gate = new();
    private long _passedBytes;
    private long _droppedBytes;
    private int _framesSeen;
    private int _midFrameSent;
    private bool _triggered;

    private HalfOpenBlackholeFaultPlan(
        HalfOpenFaultMode mode,
        FaultDirection targetDirection,
        long? afterBytes,
        int? afterFrames,
        int midFrameBytes,
        byte? frameDelimiter,
        string? resetReason)
    {
        _mode = mode;
        _targetDirection = targetDirection;
        _afterBytes = afterBytes;
        _afterFrames = afterFrames;
        _midFrameBytes = midFrameBytes;
        _frameDelimiter = frameDelimiter;
        _resetReason = resetReason ?? "Simulated TCP RST (connection reset by peer).";
    }

    public long PassedBytes => Interlocked.Read(ref _passedBytes);
    public long DroppedBytes => Interlocked.Read(ref _droppedBytes);
    public bool BlackholeTriggered => Volatile.Read(ref _triggered) && _mode == HalfOpenFaultMode.SilentBlackhole;
    public bool ResetInjected => Volatile.Read(ref _triggered) && _mode == HalfOpenFaultMode.TcpReset;

    public static HalfOpenBlackholeFaultPlan SilentAfterBytes(long bytes, FaultDirection direction = FaultDirection.Inbound)
    {
        if (bytes < 0) throw new ArgumentOutOfRangeException(nameof(bytes), "Byte threshold cannot be negative.");
        return new HalfOpenBlackholeFaultPlan(HalfOpenFaultMode.SilentBlackhole, direction, bytes, null, 0, null, null);
    }

    public static HalfOpenBlackholeFaultPlan SilentAfterFrames(
        int frames, byte? frameDelimiter = null, FaultDirection direction = FaultDirection.Inbound)
    {
        if (frames < 0) throw new ArgumentOutOfRangeException(nameof(frames), "Frame threshold cannot be negative.");
        return new HalfOpenBlackholeFaultPlan(HalfOpenFaultMode.SilentBlackhole, direction, null, frames, 0, frameDelimiter, null);
    }

    public static HalfOpenBlackholeFaultPlan TcpResetAfterBytes(
        long bytes, FaultDirection direction = FaultDirection.Inbound, string? reason = null)
    {
        if (bytes < 0) throw new ArgumentOutOfRangeException(nameof(bytes), "Byte threshold cannot be negative.");
        return new HalfOpenBlackholeFaultPlan(HalfOpenFaultMode.TcpReset, direction, bytes, null, 0, null, reason);
    }

    public static HalfOpenBlackholeFaultPlan TcpResetAfterFrames(
        int frames, int midFrameBytes = 0, byte? frameDelimiter = null,
        FaultDirection direction = FaultDirection.Inbound, string? reason = null)
    {
        if (frames < 0) throw new ArgumentOutOfRangeException(nameof(frames), "Frame threshold cannot be negative.");
        if (midFrameBytes < 0) throw new ArgumentOutOfRangeException(nameof(midFrameBytes), "Mid-frame byte count cannot be negative.");
        return new HalfOpenBlackholeFaultPlan(
            HalfOpenFaultMode.TcpReset, direction, null, frames, midFrameBytes, frameDelimiter, reason);
    }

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

        (int forwardCount, bool triggerNow) = EvaluateSlice(payload.Span);
        if (forwardCount > 0)
        {
            await next(payload.Slice(0, forwardCount), ct);
            Interlocked.Add(ref _passedBytes, forwardCount);
        }

        int dropped = payload.Length - forwardCount;
        if (dropped > 0)
        {
            Interlocked.Add(ref _droppedBytes, dropped);
        }

        if (triggerNow && _mode == HalfOpenFaultMode.TcpReset)
        {
            if (forwardCount > 0)
            {
                await Task.Yield();
            }

            await destination.CompleteAsync(new IOException(_resetReason));
            throw new FaultTerminatedException(_resetReason);
        }
    }

    public ValueTask OnCompleteAsync(
        FaultDirection direction,
        PipeWriter destination,
        CancellationToken ct) => ValueTask.CompletedTask;

    private (int ForwardCount, bool TriggerNow) EvaluateSlice(ReadOnlySpan<byte> span)
    {
        lock (_gate)
        {
            if (_triggered)
            {
                return (0, false);
            }

            if (_afterBytes is { } byteLimit)
            {
                long current = Interlocked.Read(ref _passedBytes);
                long remaining = byteLimit - current;
                if (remaining <= 0)
                {
                    _triggered = true;
                    return (0, true);
                }

                if (span.Length > remaining)
                {
                    _triggered = true;
                    return ((int)remaining, true);
                }

                if (span.Length == remaining)
                {
                    _triggered = true;
                    return (span.Length, true);
                }

                return (span.Length, false);
            }

            return EvaluateFrameThreshold(span);
        }
    }

    private (int ForwardCount, bool TriggerNow) EvaluateFrameThreshold(ReadOnlySpan<byte> span)
    {
        int frameLimit = _afterFrames ?? 0;
        if (_frameDelimiter is not { } delimiter)
        {
            if (_framesSeen < frameLimit)
            {
                _framesSeen++;
                return (span.Length, false);
            }

            int mid = Math.Min(span.Length, Math.Max(0, _midFrameBytes - _midFrameSent));
            _midFrameSent += mid;
            if (_midFrameSent >= _midFrameBytes)
            {
                _triggered = true;
                return (mid, true);
            }

            return (mid, false);
        }

        for (int i = 0; i < span.Length; i++)
        {
            if (_framesSeen >= frameLimit)
            {
                int remainingMid = _midFrameBytes - _midFrameSent;
                if (remainingMid <= 0)
                {
                    _triggered = true;
                    return (i, true);
                }

                int take = Math.Min(span.Length - i, remainingMid);
                _midFrameSent += take;
                if (_midFrameSent >= _midFrameBytes)
                {
                    _triggered = true;
                    return (i + take, true);
                }

                return (i + take, false);
            }

            if (span[i] == delimiter)
            {
                _framesSeen++;
            }
        }

        return (span.Length, false);
    }
}
