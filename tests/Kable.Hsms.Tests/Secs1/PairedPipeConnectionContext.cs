namespace Kable.Hsms.Tests.Secs1;

using System;
using System.IO.Pipelines;
using System.Threading;
using System.Threading.Tasks;
using Kable.Core;
using Kable.Testing.Faults;

internal sealed class PairedPipeConnectionContext : IConnectionContext
{
    private readonly Pipe _inbound;
    private readonly Pipe _outbound;
    private readonly CancellationTokenSource _cts = new();
    private int _disposed;

    public string ConnectionId { get; }
    public string EndpointDescription { get; }
    public PipeReader Input => _inbound.Reader;
    public PipeWriter Output => _outbound.Writer;
    public CancellationToken ConnectionClosed => _cts.Token;

    private PairedPipeConnectionContext(string connectionId, Pipe inbound, Pipe outbound)
    {
        ConnectionId = connectionId;
        EndpointDescription = $"InMemoryPipe:{connectionId}";
        _inbound = inbound;
        _outbound = outbound;
    }

    public static (PairedPipeConnectionContext Left, PairedPipeConnectionContext Right) CreatePair()
    {
        var leftToRight = new Pipe();
        var rightToLeft = new Pipe();
        var left = new PairedPipeConnectionContext("left", rightToLeft, leftToRight);
        var right = new PairedPipeConnectionContext("right", leftToRight, rightToLeft);
        return (left, right);
    }

    public void Abort(string reason)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        _cts.Cancel();
        _inbound.Reader.CancelPendingRead();
        _outbound.Writer.CancelPendingFlush();
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _cts.CancelAsync();
        await _outbound.Writer.CompleteAsync();
        await _inbound.Reader.CompleteAsync();
        _cts.Dispose();
    }
}

internal sealed class CorruptByteFaultPlan : IFaultPlan
{
    private readonly FaultDirection _direction;
    private readonly int _targetByteIndex;
    private readonly int _maxCorruptions;
    private long _seenBytes;
    private int _corruptionsApplied;

    public int CorruptionsApplied => Volatile.Read(ref _corruptionsApplied);

    public CorruptByteFaultPlan(FaultDirection direction, int targetByteIndex, int maxCorruptions = 1)
    {
        _direction = direction;
        _targetByteIndex = targetByteIndex;
        _maxCorruptions = maxCorruptions;
    }

    public async ValueTask OnBytesAsync(
        FaultDirection direction,
        ReadOnlyMemory<byte> payload,
        PipeWriter destination,
        FaultForwardDelegate next,
        CancellationToken ct)
    {
        if (direction != _direction || payload.IsEmpty)
        {
            await next(payload, ct);
            return;
        }

        long start = Interlocked.Add(ref _seenBytes, payload.Length) - payload.Length;
        long end = start + payload.Length;
        if (Volatile.Read(ref _corruptionsApplied) < _maxCorruptions
            && _targetByteIndex >= start
            && _targetByteIndex < end)
        {
            byte[] copy = payload.ToArray();
            copy[(int)(_targetByteIndex - start)] ^= 0x5A;
            Interlocked.Increment(ref _corruptionsApplied);
            await next(copy, ct);
            return;
        }

        await next(payload, ct);
    }

    public ValueTask OnCompleteAsync(FaultDirection direction, PipeWriter destination, CancellationToken ct)
        => ValueTask.CompletedTask;
}
