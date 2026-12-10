namespace Kable.Testing.Faults;

using System;
using System.IO.Pipelines;
using System.Threading;
using System.Threading.Tasks;

public sealed class DribbleFaultPlan : IFaultPlan
{
    private readonly int _chunkSize;
    private readonly TimeSpan _interChunkDelay;
    private readonly bool _applyToInbound;
    private readonly bool _applyToOutbound;
    private readonly bool _yieldBetweenChunks;
    private long _inboundChunksEmitted;
    private long _outboundChunksEmitted;

    public DribbleFaultPlan(
        int chunkSize = 1,
        TimeSpan? interChunkDelay = null,
        bool applyToInbound = true,
        bool applyToOutbound = true,
        bool yieldBetweenChunks = true)
    {
        if (chunkSize < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(chunkSize), "Chunk size must be at least 1 byte.");
        }

        _chunkSize = chunkSize;
        _interChunkDelay = interChunkDelay ?? TimeSpan.Zero;
        _applyToInbound = applyToInbound;
        _applyToOutbound = applyToOutbound;
        _yieldBetweenChunks = yieldBetweenChunks;
    }

    public long InboundChunksEmitted => Interlocked.Read(ref _inboundChunksEmitted);
    public long OutboundChunksEmitted => Interlocked.Read(ref _outboundChunksEmitted);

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

        bool shouldDribble = direction == FaultDirection.Inbound ? _applyToInbound : _applyToOutbound;
        if (!shouldDribble)
        {
            await next(payload, ct);
            return;
        }

        int offset = 0;
        while (offset < payload.Length)
        {
            int count = Math.Min(_chunkSize, payload.Length - offset);
            ReadOnlyMemory<byte> slice = payload.Slice(offset, count);
            await next(slice, ct);
            RecordChunk(direction);
            offset += count;

            if (offset < payload.Length)
            {
                if (_interChunkDelay > TimeSpan.Zero)
                {
                    await Task.Delay(_interChunkDelay, ct);
                }
                else if (_yieldBetweenChunks)
                {
                    await Task.Yield();
                }
            }
        }
    }

    public ValueTask OnCompleteAsync(
        FaultDirection direction,
        PipeWriter destination,
        CancellationToken ct) => ValueTask.CompletedTask;

    private void RecordChunk(FaultDirection direction)
    {
        if (direction == FaultDirection.Inbound)
        {
            Interlocked.Increment(ref _inboundChunksEmitted);
        }
        else
        {
            Interlocked.Increment(ref _outboundChunksEmitted);
        }
    }
}
