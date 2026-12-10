namespace Kable.Testing.Faults;

using System;
using System.Buffers;
using System.IO.Pipelines;
using System.Threading;
using System.Threading.Tasks;

public sealed class CoalesceFaultPlan : IFaultPlan
{
    private readonly int _frameCount;
    private readonly byte? _frameDelimiter;
    private readonly FaultDirection _targetDirection;
    private readonly ArrayBufferWriter<byte> _buffer = new();
    private int _bufferedFrames;
    private long _coalescedFlushes;

    public CoalesceFaultPlan(
        int frameCount = 2,
        byte? frameDelimiter = null,
        FaultDirection targetDirection = FaultDirection.Inbound)
    {
        if (frameCount < 2)
        {
            throw new ArgumentOutOfRangeException(nameof(frameCount), "Frame count must be at least 2 to coalesce.");
        }

        _frameCount = frameCount;
        _frameDelimiter = frameDelimiter;
        _targetDirection = targetDirection;
    }

    public long CoalescedFlushes => Interlocked.Read(ref _coalescedFlushes);

    public async ValueTask OnBytesAsync(
        FaultDirection direction,
        ReadOnlyMemory<byte> payload,
        PipeWriter destination,
        FaultForwardDelegate next,
        CancellationToken ct)
    {
        if (payload.IsEmpty)
        {
            return;
        }

        if (direction != _targetDirection)
        {
            await next(payload, ct);
            return;
        }

        byte[]? combined = null;
        lock (_buffer)
        {
            _buffer.Write(payload.Span);
            _bufferedFrames += CountFrames(payload.Span);

            if (_bufferedFrames >= _frameCount)
            {
                combined = _buffer.WrittenSpan.ToArray();
                _buffer.Clear();
                _bufferedFrames = 0;
            }
        }

        if (combined is not null)
        {
            Interlocked.Increment(ref _coalescedFlushes);
            await next(combined, ct);
        }
    }

    public async ValueTask OnCompleteAsync(
        FaultDirection direction,
        PipeWriter destination,
        CancellationToken ct)
    {
        if (direction != _targetDirection)
        {
            return;
        }

        byte[]? remaining = null;
        lock (_buffer)
        {
            if (_buffer.WrittenCount > 0)
            {
                remaining = _buffer.WrittenSpan.ToArray();
                _buffer.Clear();
                _bufferedFrames = 0;
            }
        }

        if (remaining is not null)
        {
            await destination.WriteAsync(remaining, ct);
        }
    }

    private int CountFrames(ReadOnlySpan<byte> span)
    {
        if (_frameDelimiter is not { } delimiter)
        {
            return 1;
        }

        int count = 0;
        for (int i = 0; i < span.Length; i++)
        {
            if (span[i] == delimiter)
            {
                count++;
            }
        }

        return count;
    }
}
