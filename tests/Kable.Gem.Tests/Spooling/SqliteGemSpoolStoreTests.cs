namespace Kable.Gem.Tests.Spooling;

using System;
using System.IO;
using System.Threading.Tasks;
using Common.Testing.IO;
using Kable.Gem.Abstractions;
using Kable.Gem.Spooling;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Time.Testing;
using Common.Testing.Traits;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Integration)]
public sealed class SqliteGemSpoolStoreTests : IAsyncLifetime
{
    private readonly TempDirectoryScope _tempScope = new("kable-gem-spool-tests");
    private readonly string _dbPath;

    public SqliteGemSpoolStoreTests()
    {
        _dbPath = _tempScope.GetPath(Path.Combine("nested", "spool.db"));
    }

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync()
    {
        _tempScope.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task WalPersistence_SurvivesCloseAndReopen_InFifoOrder()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 11, 2, 0, 0, TimeSpan.Zero));
        long firstSeqId;

        await using (var store1 = new SqliteGemSpoolStore(_dbPath, maxSpoolCount: 100, GemSpoolFullPolicy.Overwrite, clock))
        {
            (await store1.EnqueueAsync(6, 11, new byte[] { 0x10, 0x20 }, replyExpected: true)).ShouldBeTrue();
            clock.Advance(TimeSpan.FromSeconds(2));
            (await store1.EnqueueAsync(5, 1, new byte[] { 0x30 }, replyExpected: false)).ShouldBeTrue();
            clock.Advance(TimeSpan.FromSeconds(2));
            (await store1.EnqueueAsync(6, 13, ReadOnlyMemory<byte>.Empty, replyExpected: true)).ShouldBeTrue();

            var initial = await store1.PeekBatchAsync(1);
            initial.ShouldHaveSingleItem();
            firstSeqId = initial[0].SequenceId;
            await store1.DeleteUpToAsync(firstSeqId);
        }

        await using var store2 = new SqliteGemSpoolStore(_dbPath, maxSpoolCount: 100, GemSpoolFullPolicy.Overwrite, clock);
        var recovered = await store2.PeekBatchAsync(10);

        recovered.Count.ShouldBe(2);
        (recovered[0].SequenceId > firstSeqId).ShouldBeTrue();
        (recovered[0].SequenceId < recovered[1].SequenceId).ShouldBeTrue();
        recovered[0].Stream.ShouldBe((byte)5);
        recovered[0].Function.ShouldBe((byte)1);
        recovered[0].ReplyExpected.ShouldBeFalse();
        recovered[0].Body.ToArray().ShouldBe(new byte[] { 0x30 });

        recovered[1].Stream.ShouldBe((byte)6);
        recovered[1].Function.ShouldBe((byte)13);
        recovered[1].ReplyExpected.ShouldBeTrue();
        recovered[1].Body.ToArray().ShouldBeEmpty();

        var stats = await store2.GetStatsAsync();
        stats.Count.ShouldBe(2);
        stats.TotalEnqueued.ShouldBe(3);
        stats.TotalTransmitted.ShouldBe(1);
        stats.TotalDropped.ShouldBe(0);
        stats.OldestUtc.ShouldBe(recovered[0].EnqueuedUtc);
    }

    [Fact]
    public async Task OverwritePolicy_DeletesOldestRowInSqlite()
    {
        await using var store = new SqliteGemSpoolStore(_dbPath, maxSpoolCount: 2, GemSpoolFullPolicy.Overwrite);

        (await store.EnqueueAsync(6, 11, new byte[] { 1 })).ShouldBeTrue();
        (await store.EnqueueAsync(6, 11, new byte[] { 2 })).ShouldBeTrue();
        (await store.EnqueueAsync(6, 11, new byte[] { 3 })).ShouldBeTrue();

        var batch = await store.PeekBatchAsync(10);
        batch.Count.ShouldBe(2);
        batch[0].Body.ToArray().ShouldBe(new byte[] { 2 });
        batch[1].Body.ToArray().ShouldBe(new byte[] { 3 });

        var stats = await store.GetStatsAsync();
        stats.Count.ShouldBe(2);
        stats.TotalEnqueued.ShouldBe(3);
        stats.TotalDropped.ShouldBe(1);
    }

    [Fact]
    public async Task DiscardNewPolicy_RejectsNewRowAndPersistsDroppedCount()
    {
        await using (var store1 = new SqliteGemSpoolStore(_dbPath, maxSpoolCount: 2, GemSpoolFullPolicy.DiscardNew))
        {
            (await store1.EnqueueAsync(6, 11, new byte[] { 1 })).ShouldBeTrue();
            (await store1.EnqueueAsync(6, 11, new byte[] { 2 })).ShouldBeTrue();
            (await store1.EnqueueAsync(6, 11, new byte[] { 3 })).ShouldBeFalse();
        }

        await using var store2 = new SqliteGemSpoolStore(_dbPath, maxSpoolCount: 2, GemSpoolFullPolicy.DiscardNew);
        var batch = await store2.PeekBatchAsync(10);
        batch.Count.ShouldBe(2);
        batch[0].Body.ToArray().ShouldBe(new byte[] { 1 });
        batch[1].Body.ToArray().ShouldBe(new byte[] { 2 });

        var stats = await store2.GetStatsAsync();
        stats.Count.ShouldBe(2);
        stats.TotalEnqueued.ShouldBe(2);
        stats.TotalDropped.ShouldBe(1);
    }

    [Fact]
    public async Task PurgeAsync_RemovesAllRowsInSqlite()
    {
        await using var store = new SqliteGemSpoolStore(_dbPath, maxSpoolCount: 10, GemSpoolFullPolicy.Overwrite);
        await store.EnqueueAsync(6, 11, new byte[] { 0xAA });
        await store.EnqueueAsync(6, 11, new byte[] { 0xBB });

        await store.PurgeAsync();

        (await store.PeekBatchAsync(10)).ShouldBeEmpty();
        var stats = await store.GetStatsAsync();
        stats.Count.ShouldBe(0);
        stats.OldestUtc.ShouldBeNull();
    }

    [Fact]
    public async Task ConcurrentOperations_RemainConsistent()
    {
        await using var store = new SqliteGemSpoolStore(_dbPath, maxSpoolCount: 100, GemSpoolFullPolicy.Overwrite);
        Task<bool>[] tasks = new Task<bool>[16];
        for (int i = 0; i < tasks.Length; i++)
        {
            byte value = (byte)i;
            tasks[i] = store.EnqueueAsync(6, 11, new[] { value });
        }

        bool[] results = await Task.WhenAll(tasks);
        results.ShouldAllBe(x => x);

        var stats = await store.GetStatsAsync();
        stats.Count.ShouldBe(16);
        stats.TotalEnqueued.ShouldBe(16);
    }

    [Fact]
    public async Task GemOptionsConstructor_AndDisposeGuard_WorkAsExpected()
    {
        var options = new GemOptions
        {
            SpoolDatabasePath = _dbPath,
            MaxSpoolCount = 5,
            SpoolFullPolicy = GemSpoolFullPolicy.DiscardNew
        };

        var store = new SqliteGemSpoolStore(options);
        (await store.EnqueueAsync(6, 11, new byte[] { 0x55 })).ShouldBeTrue();
        await store.DisposeAsync();
        await store.DisposeAsync();

        await Should.ThrowAsync<ObjectDisposedException>(() => store.EnqueueAsync(6, 11, ReadOnlyMemory<byte>.Empty));
        await Should.ThrowAsync<ObjectDisposedException>(() => store.PeekBatchAsync(1));
        await Should.ThrowAsync<ObjectDisposedException>(() => store.GetStatsAsync());
    }

    [Fact]
    public async Task ExternalConnectionFactory_RespectsOwnsConnectionFlag()
    {
        await using var sharedConn = new SqliteConnection("Data Source=:memory:");
        await sharedConn.OpenAsync();

        await using (var unownedStore = new SqliteGemSpoolStore(() => sharedConn, ownsConnection: false, maxSpoolCount: 10))
        {
            (await unownedStore.EnqueueAsync(6, 11, new byte[] { 0x11, 0x22 })).ShouldBeTrue();
            var stats = await unownedStore.GetStatsAsync();
            stats.Count.ShouldBe(1);
        }

        // External connection remains open when ownsConnection is false
        sharedConn.State.ShouldBe(System.Data.ConnectionState.Open);

        await using (var verifyStore = new SqliteGemSpoolStore(() => sharedConn, ownsConnection: false, maxSpoolCount: 10))
        {
            var batch = await verifyStore.PeekBatchAsync(5);
            var record = batch.ShouldHaveSingleItem();
            record.Body.ToArray().ShouldBe(new byte[] { 0x11, 0x22 });
        }

        var ownedConn = new SqliteConnection("Data Source=:memory:");
        await using (var ownedStore = new SqliteGemSpoolStore(() => ownedConn, ownsConnection: true, maxSpoolCount: 10))
        {
            (await ownedStore.EnqueueAsync(5, 1, new byte[] { 0x33 })).ShouldBeTrue();
        }

        ownedConn.State.ShouldBe(System.Data.ConnectionState.Closed);
    }
}
