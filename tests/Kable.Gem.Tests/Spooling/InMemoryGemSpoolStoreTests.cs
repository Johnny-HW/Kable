namespace Kable.Gem.Tests.Spooling;

using System;
using System.Threading.Tasks;
using Kable.Gem.Abstractions;
using Kable.Gem.Spooling;
using Microsoft.Extensions.Time.Testing;
using Xunit;

public sealed class InMemoryGemSpoolStoreTests
{
    [Fact]
    public async Task EnqueuePeekDelete_PreservesFifoOrderAndCounters()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 11, 1, 0, 0, TimeSpan.Zero));
        await using var store = new InMemoryGemSpoolStore(maxSpoolCount: 10, GemSpoolFullPolicy.Overwrite, clock);

        byte[] mutableBuffer = [0x01, 0x02, 0x03];
        Assert.True(await store.EnqueueAsync(6, 11, mutableBuffer, replyExpected: true));
        mutableBuffer[0] = 0xFF;

        clock.Advance(TimeSpan.FromSeconds(5));
        Assert.True(await store.EnqueueAsync(5, 1, new byte[] { 0xAA }, replyExpected: false));

        var batch = await store.PeekBatchAsync(10);
        Assert.Equal(2, batch.Count);
        Assert.Equal((byte)6, batch[0].Stream);
        Assert.Equal((byte)11, batch[0].Function);
        Assert.True(batch[0].ReplyExpected);
        Assert.Equal(new byte[] { 0x01, 0x02, 0x03 }, batch[0].Body.ToArray());
        Assert.Equal((byte)5, batch[1].Stream);
        Assert.False(batch[1].ReplyExpected);
        Assert.True(batch[0].SequenceId < batch[1].SequenceId);

        await store.DeleteUpToAsync(batch[0].SequenceId);
        var remaining = await store.PeekBatchAsync(10);
        Assert.Single(remaining);
        Assert.Equal(batch[1].SequenceId, remaining[0].SequenceId);

        var stats = await store.GetStatsAsync();
        Assert.Equal(1, stats.Count);
        Assert.Equal(2, stats.TotalEnqueued);
        Assert.Equal(1, stats.TotalTransmitted);
        Assert.Equal(0, stats.TotalDropped);
        Assert.Equal(batch[1].EnqueuedUtc, stats.OldestUtc);
    }

    [Fact]
    public async Task OverwritePolicy_EvictsOldestOnOverflow()
    {
        await using var store = new InMemoryGemSpoolStore(maxSpoolCount: 2, GemSpoolFullPolicy.Overwrite);

        Assert.True(await store.EnqueueAsync(6, 11, new byte[] { 1 }));
        Assert.True(await store.EnqueueAsync(6, 11, new byte[] { 2 }));
        Assert.True(await store.EnqueueAsync(6, 11, new byte[] { 3 }));

        var batch = await store.PeekBatchAsync(5);
        Assert.Equal(2, batch.Count);
        Assert.Equal(new byte[] { 2 }, batch[0].Body.ToArray());
        Assert.Equal(new byte[] { 3 }, batch[1].Body.ToArray());

        var stats = await store.GetStatsAsync();
        Assert.Equal(2, stats.Count);
        Assert.Equal(3, stats.TotalEnqueued);
        Assert.Equal(1, stats.TotalDropped);
    }

    [Fact]
    public async Task DiscardNewPolicy_RejectsNewAndTracksDroppedCount()
    {
        await using var store = new InMemoryGemSpoolStore(maxSpoolCount: 2, GemSpoolFullPolicy.DiscardNew);

        Assert.True(await store.EnqueueAsync(6, 11, new byte[] { 1 }));
        Assert.True(await store.EnqueueAsync(6, 11, new byte[] { 2 }));
        Assert.False(await store.EnqueueAsync(6, 11, new byte[] { 3 }));

        var batch = await store.PeekBatchAsync(5);
        Assert.Equal(2, batch.Count);
        Assert.Equal(new byte[] { 1 }, batch[0].Body.ToArray());
        Assert.Equal(new byte[] { 2 }, batch[1].Body.ToArray());

        var stats = await store.GetStatsAsync();
        Assert.Equal(2, stats.Count);
        Assert.Equal(2, stats.TotalEnqueued);
        Assert.Equal(1, stats.TotalDropped);
    }

    [Fact]
    public async Task PurgeAsync_ClearsRecordsWithoutIncrementingTransmitted()
    {
        await using var store = new InMemoryGemSpoolStore(maxSpoolCount: 5, GemSpoolFullPolicy.Overwrite);
        await store.EnqueueAsync(6, 11, new byte[] { 1 });
        await store.EnqueueAsync(6, 11, new byte[] { 2 });

        await store.PurgeAsync();

        var batch = await store.PeekBatchAsync(10);
        Assert.Empty(batch);

        var stats = await store.GetStatsAsync();
        Assert.Equal(0, stats.Count);
        Assert.Equal(2, stats.TotalEnqueued);
        Assert.Equal(0, stats.TotalTransmitted);
        Assert.Null(stats.OldestUtc);
    }

    [Fact]
    public async Task DisposeAsync_RejectsSubsequentOperations()
    {
        var store = new InMemoryGemSpoolStore();
        await store.DisposeAsync();
        await store.DisposeAsync();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => store.EnqueueAsync(6, 11, ReadOnlyMemory<byte>.Empty));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => store.PeekBatchAsync(1));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => store.GetStatsAsync());
    }
}
