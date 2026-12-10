namespace Kable.Gem.Abstractions;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// Overflow policy applied when the GEM spool reaches <see cref="GemOptions.MaxSpoolCount"/>.
/// </summary>
public enum GemSpoolFullPolicy
{
    Overwrite = 0,
    DiscardNew = 1
}

/// <summary>
/// Immutable persisted spool entry representing an unsent primary SECS-II message.
/// </summary>
public sealed record GemSpoolRecord(
    long SequenceId,
    byte Stream,
    byte Function,
    ReadOnlyMemory<byte> Body,
    DateTimeOffset EnqueuedUtc,
    bool ReplyExpected = true);

/// <summary>
/// Snapshot of spool storage counters and oldest queued message timestamp.
/// </summary>
public sealed record GemSpoolStats(
    long Count,
    long TotalEnqueued,
    long TotalTransmitted,
    long TotalDropped,
    DateTimeOffset? OldestUtc);

/// <summary>
/// Persistent FIFO spool store for SEMI E30 message spooling.
/// </summary>
public interface IGemSpoolStore : IAsyncDisposable
{
    Task<bool> EnqueueAsync(
        byte stream,
        byte function,
        ReadOnlyMemory<byte> body,
        bool replyExpected = true,
        CancellationToken ct = default);

    Task<IReadOnlyList<GemSpoolRecord>> PeekBatchAsync(int maxCount, CancellationToken ct = default);
    Task DeleteUpToAsync(long maxSequenceId, CancellationToken ct = default);
    Task PurgeAsync(CancellationToken ct = default);
    Task<GemSpoolStats> GetStatsAsync(CancellationToken ct = default);
}
