namespace Kable.Gem.Spooling;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Abstractions;

/// <summary>
/// Thread-safe bounded in-memory <see cref="IGemSpoolStore"/> implementation.
/// </summary>
public sealed class InMemoryGemSpoolStore : IGemSpoolStore
{
    private readonly object _sync = new();
    private readonly Queue<GemSpoolRecord> _queue = new();
    private readonly int _maxSpoolCount;
    private readonly GemSpoolFullPolicy _fullPolicy;
    private readonly TimeProvider _timeProvider;
    private long _nextSequenceId;
    private long _totalEnqueued;
    private long _totalTransmitted;
    private long _totalDropped;
    private bool _disposed;

    public InMemoryGemSpoolStore()
        : this(new GemOptions())
    {
    }

    public InMemoryGemSpoolStore(GemOptions options)
        : this(
            (options ?? throw new ArgumentNullException(nameof(options))).MaxSpoolCount,
            options.SpoolFullPolicy,
            options.TimeProvider)
    {
    }

    public InMemoryGemSpoolStore(
        int maxSpoolCount,
        GemSpoolFullPolicy fullPolicy = GemSpoolFullPolicy.Overwrite,
        TimeProvider? timeProvider = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxSpoolCount, 1);
        if (!Enum.IsDefined(fullPolicy))
        {
            throw new ArgumentOutOfRangeException(nameof(fullPolicy), fullPolicy, "Unsupported spool full policy.");
        }

        _maxSpoolCount = maxSpoolCount;
        _fullPolicy = fullPolicy;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public Task<bool> EnqueueAsync(
        byte stream,
        byte function,
        ReadOnlyMemory<byte> body,
        bool replyExpected = true,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ReadOnlyMemory<byte> payload = body.IsEmpty ? ReadOnlyMemory<byte>.Empty : body.ToArray();

        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_queue.Count >= _maxSpoolCount)
            {
                if (_fullPolicy == GemSpoolFullPolicy.DiscardNew)
                {
                    _totalDropped++;
                    return Task.FromResult(false);
                }

                while (_queue.Count >= _maxSpoolCount)
                {
                    _queue.Dequeue();
                    _totalDropped++;
                }
            }

            long seq = ++_nextSequenceId;
            var record = new GemSpoolRecord(
                seq,
                stream,
                function,
                payload,
                _timeProvider.GetUtcNow(),
                replyExpected);
            _queue.Enqueue(record);
            _totalEnqueued++;
            return Task.FromResult(true);
        }
    }

    public Task<IReadOnlyList<GemSpoolRecord>> PeekBatchAsync(int maxCount, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfNegative(maxCount);

        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (maxCount == 0 || _queue.Count == 0)
            {
                return Task.FromResult<IReadOnlyList<GemSpoolRecord>>(Array.Empty<GemSpoolRecord>());
            }

            int count = Math.Min(maxCount, _queue.Count);
            var batch = new GemSpoolRecord[count];
            int index = 0;
            foreach (GemSpoolRecord item in _queue)
            {
                batch[index++] = item;
                if (index == count)
                {
                    break;
                }
            }

            return Task.FromResult<IReadOnlyList<GemSpoolRecord>>(batch);
        }
    }

    public Task DeleteUpToAsync(long maxSequenceId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            while (_queue.Count > 0 && _queue.Peek().SequenceId <= maxSequenceId)
            {
                _queue.Dequeue();
                _totalTransmitted++;
            }
        }

        return Task.CompletedTask;
    }

    public Task PurgeAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _queue.Clear();
        }

        return Task.CompletedTask;
    }

    public Task<GemSpoolStats> GetStatsAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            DateTimeOffset? oldest = _queue.Count > 0 ? _queue.Peek().EnqueuedUtc : null;
            return Task.FromResult(new GemSpoolStats(
                _queue.Count,
                _totalEnqueued,
                _totalTransmitted,
                _totalDropped,
                oldest));
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return ValueTask.CompletedTask;
            }

            _disposed = true;
            _queue.Clear();
        }

        return ValueTask.CompletedTask;
    }
}
