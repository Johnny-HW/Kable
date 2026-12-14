namespace Kable.Gem.Tests.Spooling;

using System;
using System.Threading.Tasks;
using Kable.Gem.Abstractions;
using Kable.Gem.Spooling;
using Microsoft.Extensions.Time.Testing;
using Common.Testing.Traits;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class InMemoryGemSpoolStoreTests
{
    [Fact]
    public async Task EnqueuePeekDelete_PreservesFifoOrderAndCounters()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 11, 1, 0, 0, TimeSpan.Zero));
        await using var store = new InMemoryGemSpoolStore(maxSpoolCount: 10, GemSpoolFullPolicy.Overwrite, clock);

        byte[] mutableBuffer = [0x01, 0x02, 0x03];
        (await store.EnqueueAsync(6, 11, mutableBuffer, replyExpected: true)).ShouldBeTrue();
        mutableBuffer[0] = 0xFF;

        clock.Advance(TimeSpan.FromSeconds(5));
        (await store.EnqueueAsync(5, 1, new byte[] { 0xAA }, replyExpected: false)).ShouldBeTrue();

        var batch = await store.PeekBatchAsync(10);
        batch.Count.ShouldBe(2);
        batch[0].Stream.ShouldBe((byte)6);
        batch[0].Function.ShouldBe((byte)11);
        batch[0].ReplyExpected.ShouldBeTrue();
        batch[0].Body.ToArray().ShouldBe(new byte[] { 0x01, 0x02, 0x03 });
        batch[1].Stream.ShouldBe((byte)5);
        batch[1].ReplyExpected.ShouldBeFalse();
        (batch[0].SequenceId < batch[1].SequenceId).ShouldBeTrue();

        await store.DeleteUpToAsync(batch[0].SequenceId);
        var remaining = await store.PeekBatchAsync(10);
        remaining.ShouldHaveSingleItem();
        remaining[0].SequenceId.ShouldBe(batch[1].SequenceId);

        var stats = await store.GetStatsAsync();
        stats.Count.ShouldBe(1);
        stats.TotalEnqueued.ShouldBe(2);
        stats.TotalTransmitted.ShouldBe(1);
        stats.TotalDropped.ShouldBe(0);
        stats.OldestUtc.ShouldBe(batch[1].EnqueuedUtc);
    }

    [Fact]
    public async Task OverwritePolicy_EvictsOldestOnOverflow()
    {
        await using var store = new InMemoryGemSpoolStore(maxSpoolCount: 2, GemSpoolFullPolicy.Overwrite);

        (await store.EnqueueAsync(6, 11, new byte[] { 1 })).ShouldBeTrue();
        (await store.EnqueueAsync(6, 11, new byte[] { 2 })).ShouldBeTrue();
        (await store.EnqueueAsync(6, 11, new byte[] { 3 })).ShouldBeTrue();

        var batch = await store.PeekBatchAsync(5);
        batch.Count.ShouldBe(2);
        batch[0].Body.ToArray().ShouldBe(new byte[] { 2 });
        batch[1].Body.ToArray().ShouldBe(new byte[] { 3 });

        var stats = await store.GetStatsAsync();
        stats.Count.ShouldBe(2);
        stats.TotalEnqueued.ShouldBe(3);
        stats.TotalDropped.ShouldBe(1);
    }

    [Fact]
    public async Task DiscardNewPolicy_RejectsNewAndTracksDroppedCount()
    {
        await using var store = new InMemoryGemSpoolStore(maxSpoolCount: 2, GemSpoolFullPolicy.DiscardNew);

        (await store.EnqueueAsync(6, 11, new byte[] { 1 })).ShouldBeTrue();
        (await store.EnqueueAsync(6, 11, new byte[] { 2 })).ShouldBeTrue();
        (await store.EnqueueAsync(6, 11, new byte[] { 3 })).ShouldBeFalse();

        var batch = await store.PeekBatchAsync(5);
        batch.Count.ShouldBe(2);
        batch[0].Body.ToArray().ShouldBe(new byte[] { 1 });
        batch[1].Body.ToArray().ShouldBe(new byte[] { 2 });

        var stats = await store.GetStatsAsync();
        stats.Count.ShouldBe(2);
        stats.TotalEnqueued.ShouldBe(2);
        stats.TotalDropped.ShouldBe(1);
    }

    [Fact]
    public async Task PurgeAsync_ClearsRecordsWithoutIncrementingTransmitted()
    {
        await using var store = new InMemoryGemSpoolStore(maxSpoolCount: 5, GemSpoolFullPolicy.Overwrite);
        await store.EnqueueAsync(6, 11, new byte[] { 1 });
        await store.EnqueueAsync(6, 11, new byte[] { 2 });

        await store.PurgeAsync();

        var batch = await store.PeekBatchAsync(10);
        batch.ShouldBeEmpty();

        var stats = await store.GetStatsAsync();
        stats.Count.ShouldBe(0);
        stats.TotalEnqueued.ShouldBe(2);
        stats.TotalTransmitted.ShouldBe(0);
        stats.OldestUtc.ShouldBeNull();
    }

    [Fact]
    public async Task DisposeAsync_RejectsSubsequentOperations()
    {
        var store = new InMemoryGemSpoolStore();
        await store.DisposeAsync();
        await store.DisposeAsync();

        await Should.ThrowAsync<ObjectDisposedException>(() => store.EnqueueAsync(6, 11, ReadOnlyMemory<byte>.Empty));
        await Should.ThrowAsync<ObjectDisposedException>(() => store.PeekBatchAsync(1));
        await Should.ThrowAsync<ObjectDisposedException>(() => store.GetStatsAsync());
    }
}
