namespace Kable.Hsms.Secs1;

using System;
using System.Buffers;
using System.IO.Pipelines;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

internal enum Secs1ReadStatus
{
    Ok = 0,
    Timeout = 1,
    Eof = 2
}

internal sealed class Secs1WireReader
{
    private readonly PipeReader _input;
    private readonly TimeProvider _timeProvider;
    private readonly Channel<ReadOnlyMemory<byte>> _rxChannel = Channel.CreateUnbounded<ReadOnlyMemory<byte>>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
    private ReadOnlyMemory<byte> _currentChunk = ReadOnlyMemory<byte>.Empty;
    private int _currentOffset;

    public Secs1WireReader(PipeReader input, TimeProvider timeProvider)
    {
        _input = input;
        _timeProvider = timeProvider;
    }

    public bool HasBufferedData => _currentOffset < _currentChunk.Length || _rxChannel.Reader.TryPeek(out _);

    public async Task PumpInputAsync(CancellationToken ct)
    {
        Exception? completionError = null;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                ReadResult result = await _input.ReadAsync(ct).ConfigureAwait(false);
                ReadOnlySequence<byte> buffer = result.Buffer;
                if (!buffer.IsEmpty)
                {
                    byte[] copy = buffer.ToArray();
                    _rxChannel.Writer.TryWrite(copy);
                }

                _input.AdvanceTo(buffer.End);
                if (result.IsCompleted)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Normal shutdown
        }
        catch (Exception ex)
        {
            completionError = ex;
        }
        finally
        {
            _rxChannel.Writer.TryComplete(completionError);
        }
    }

    public ValueTask<bool> WaitToReadAsync(CancellationToken ct)
    {
        if (HasBufferedData)
        {
            return ValueTask.FromResult(true);
        }

        return _rxChannel.Reader.WaitToReadAsync(ct);
    }

    public async ValueTask<(Secs1ReadStatus Status, byte Value)> ReadByteAsync(TimeSpan timeout, CancellationToken ct)
    {
        if (TryTakeByte(out byte immediate))
        {
            return (Secs1ReadStatus.Ok, immediate);
        }

        bool ready = await WaitForChunkWithTimeoutAsync(timeout, ct).ConfigureAwait(false);
        if (!ready)
        {
            return _rxChannel.Reader.Completion.IsCompleted
                ? (Secs1ReadStatus.Eof, (byte)0)
                : (Secs1ReadStatus.Timeout, (byte)0);
        }

        if (TryTakeByte(out byte value))
        {
            return (Secs1ReadStatus.Ok, value);
        }

        return (Secs1ReadStatus.Eof, (byte)0);
    }

    public async ValueTask<Secs1ReadStatus> ReadExactWithT1Async(
        byte[] destination,
        int offset,
        int count,
        TimeSpan t1Timeout,
        CancellationToken ct)
    {
        int remaining = count;
        int cursor = offset;

        while (remaining > 0)
        {
            int copied = CopyAvailable(destination, cursor, remaining);
            if (copied > 0)
            {
                cursor += copied;
                remaining -= copied;
                continue;
            }

            bool ready = await WaitForChunkWithTimeoutAsync(t1Timeout, ct).ConfigureAwait(false);
            if (!ready)
            {
                return _rxChannel.Reader.Completion.IsCompleted
                    ? Secs1ReadStatus.Eof
                    : Secs1ReadStatus.Timeout;
            }
        }

        return Secs1ReadStatus.Ok;
    }

    public async ValueTask DrainUntilQuietAsync(TimeSpan quietPeriod, CancellationToken ct)
    {
        while (true)
        {
            _currentChunk = ReadOnlyMemory<byte>.Empty;
            _currentOffset = 0;
            while (_rxChannel.Reader.TryRead(out _))
            {
                // Drain already buffered chunks
            }

            if (quietPeriod <= TimeSpan.Zero)
            {
                return;
            }

            bool arrived = await WaitForChunkWithTimeoutAsync(quietPeriod, ct).ConfigureAwait(false);
            if (!arrived)
            {
                return;
            }
        }
    }

    private bool TryTakeByte(out byte value)
    {
        while (_currentOffset >= _currentChunk.Length)
        {
            if (!_rxChannel.Reader.TryRead(out var next))
            {
                value = 0;
                return false;
            }

            _currentChunk = next;
            _currentOffset = 0;
        }

        value = _currentChunk.Span[_currentOffset++];
        return true;
    }

    private int CopyAvailable(byte[] destination, int offset, int count)
    {
        int totalCopied = 0;
        while (totalCopied < count)
        {
            if (_currentOffset >= _currentChunk.Length)
            {
                if (!_rxChannel.Reader.TryRead(out var next))
                {
                    break;
                }

                _currentChunk = next;
                _currentOffset = 0;
                continue;
            }

            int available = _currentChunk.Length - _currentOffset;
            int toCopy = Math.Min(available, count - totalCopied);
            _currentChunk.Span.Slice(_currentOffset, toCopy).CopyTo(destination.AsSpan(offset + totalCopied, toCopy));
            _currentOffset += toCopy;
            totalCopied += toCopy;
        }

        return totalCopied;
    }

    private async ValueTask<bool> WaitForChunkWithTimeoutAsync(TimeSpan timeout, CancellationToken ct)
    {
        if (HasBufferedData)
        {
            return true;
        }

        if (timeout <= TimeSpan.Zero)
        {
            return await _rxChannel.Reader.WaitToReadAsync(ct).ConfigureAwait(false);
        }

        using var timeoutCts = new CancellationTokenSource();
        ITimer timer = _timeProvider.CreateTimer(
            static state => _ = ((CancellationTokenSource)state!).CancelAsync(),
            timeoutCts,
            timeout,
            Timeout.InfiniteTimeSpan);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);

        try
        {
            return await _rxChannel.Reader.WaitToReadAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            return false;
        }
        finally
        {
            await timer.DisposeAsync().ConfigureAwait(false);
        }
    }
}
