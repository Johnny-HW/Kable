namespace Kable.Gem.Tests.Spooling;

using System;
using System.IO;
using System.Threading.Tasks;
using Kable.Gem.Abstractions;
using Kable.Gem.Spooling;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Time.Testing;
using Xunit;

public sealed class SqliteGemSpoolStoreTests : IAsyncLifetime
{
    private readonly string _tempDir;
    private readonly string _dbPath;

    public SqliteGemSpoolStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "kable-gem-spool-tests", Guid.NewGuid().ToString("N"));
        _dbPath = Path.Combine(_tempDir, "nested", "spool.db");
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public Task DisposeAsync()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }

        return Task.CompletedTask;
    }

    [Fact]
    public async Task WalPersistence_SurvivesCloseAndReopen_InFifoOrder()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 11, 2, 0, 0, TimeSpan.Zero));
        long firstSeqId;

        await using (var store1 = new SqliteGemSpoolStore(_dbPath, maxSpoolCount: 100, GemSpoolFullPolicy.Overwrite, clock))
        {
            Assert.True(await store1.EnqueueAsync(6, 11, new byte[] { 0x10, 0x20 }, replyExpected: true));
            clock.Advance(TimeSpan.FromSeconds(2));
            Assert.True(await store1.EnqueueAsync(5, 1, new byte[] { 0x30 }, replyExpected: false));
            clock.Advance(TimeSpan.FromSeconds(2));
            Assert.True(await store1.EnqueueAsync(6, 13, ReadOnlyMemory<byte>.Empty, replyExpected: true));

            var initial = await store1.PeekBatchAsync(1);
            Assert.Single(initial);
            firstSeqId = initial[0].SequenceId;
            await store1.DeleteUpToAsync(firstSeqId);
        }

        await using var store2 = new SqliteGemSpoolStore(_dbPath, maxSpoolCount: 100, GemSpoolFullPolicy.Overwrite, clock);
        var recovered = await store2.PeekBatchAsync(10);

        Assert.Equal(2, recovered.Count);
        Assert.True(recovered[0].SequenceId > firstSeqId);
        Assert.True(recovered[0].SequenceId < recovered[1].SequenceId);
        Assert.Equal((byte)5, recovered[0].Stream);
        Assert.Equal((byte)1, recovered[0].Function);
        Assert.False(recovered[0].ReplyExpected);
        Assert.Equal(new byte[] { 0x30 }, recovered[0].Body.ToArray());

        Assert.Equal((byte)6, recovered[1].Stream);
        Assert.Equal((byte)13, recovered[1].Function);
        Assert.True(recovered[1].ReplyExpected);
        Assert.Empty(recovered[1].Body.ToArray());

        var stats = await store2.GetStatsAsync();
        Assert.Equal(2, stats.Count);
        Assert.Equal(3, stats.TotalEnqueued);
        Assert.Equal(1, stats.TotalTransmitted);
        Assert.Equal(0, stats.TotalDropped);
        Assert.Equal(recovered[0].EnqueuedUtc, stats.OldestUtc);
    }

    [Fact]
    public async Task OverwritePolicy_DeletesOldestRowInSqlite()
    {
        await using var store = new SqliteGemSpoolStore(_dbPath, maxSpoolCount: 2, GemSpoolFullPolicy.Overwrite);

        Assert.True(await store.EnqueueAsync(6, 11, new byte[] { 1 }));
        Assert.True(await store.EnqueueAsync(6, 11, new byte[] { 2 }));
        Assert.True(await store.EnqueueAsync(6, 11, new byte[] { 3 }));

        var batch = await store.PeekBatchAsync(10);
        Assert.Equal(2, batch.Count);
        Assert.Equal(new byte[] { 2 }, batch[0].Body.ToArray());
        Assert.Equal(new byte[] { 3 }, batch[1].Body.ToArray());

        var stats = await store.GetStatsAsync();
        Assert.Equal(2, stats.Count);
        Assert.Equal(3, stats.TotalEnqueued);
        Assert.Equal(1, stats.TotalDropped);
    }

    [Fact]
    public async Task DiscardNewPolicy_RejectsNewRowAndPersistsDroppedCount()
    {
        await using (var store1 = new SqliteGemSpoolStore(_dbPath, maxSpoolCount: 2, GemSpoolFullPolicy.DiscardNew))
        {
            Assert.True(await store1.EnqueueAsync(6, 11, new byte[] { 1 }));
            Assert.True(await store1.EnqueueAsync(6, 11, new byte[] { 2 }));
            Assert.False(await store1.EnqueueAsync(6, 11, new byte[] { 3 }));
        }

        await using var store2 = new SqliteGemSpoolStore(_dbPath, maxSpoolCount: 2, GemSpoolFullPolicy.DiscardNew);
        var batch = await store2.PeekBatchAsync(10);
        Assert.Equal(2, batch.Count);
        Assert.Equal(new byte[] { 1 }, batch[0].Body.ToArray());
        Assert.Equal(new byte[] { 2 }, batch[1].Body.ToArray());

        var stats = await store2.GetStatsAsync();
        Assert.Equal(2, stats.Count);
        Assert.Equal(2, stats.TotalEnqueued);
        Assert.Equal(1, stats.TotalDropped);
    }

    [Fact]
    public async Task PurgeAsync_RemovesAllRowsInSqlite()
    {
        await using var store = new SqliteGemSpoolStore(_dbPath, maxSpoolCount: 10, GemSpoolFullPolicy.Overwrite);
        await store.EnqueueAsync(6, 11, new byte[] { 0xAA });
        await store.EnqueueAsync(6, 11, new byte[] { 0xBB });

        await store.PurgeAsync();

        Assert.Empty(await store.PeekBatchAsync(10));
        var stats = await store.GetStatsAsync();
        Assert.Equal(0, stats.Count);
        Assert.Null(stats.OldestUtc);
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
        Assert.All(results, Assert.True);

        var stats = await store.GetStatsAsync();
        Assert.Equal(16, stats.Count);
        Assert.Equal(16, stats.TotalEnqueued);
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
        Assert.True(await store.EnqueueAsync(6, 11, new byte[] { 0x55 }));
        await store.DisposeAsync();
        await store.DisposeAsync();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => store.EnqueueAsync(6, 11, ReadOnlyMemory<byte>.Empty));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => store.PeekBatchAsync(1));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => store.GetStatsAsync());
    }

    [Fact]
    public async Task ExternalConnectionFactory_RespectsOwnsConnectionFlag()
    {
        await using var sharedConn = new SqliteConnection("Data Source=:memory:");
        await sharedConn.OpenAsync();

        await using (var unownedStore = new SqliteGemSpoolStore(() => sharedConn, ownsConnection: false, maxSpoolCount: 10))
        {
            Assert.True(await unownedStore.EnqueueAsync(6, 11, new byte[] { 0x11, 0x22 }));
            var stats = await unownedStore.GetStatsAsync();
            Assert.Equal(1, stats.Count);
        }

        // External connection remains open when ownsConnection is false
        Assert.Equal(System.Data.ConnectionState.Open, sharedConn.State);

        await using (var verifyStore = new SqliteGemSpoolStore(() => sharedConn, ownsConnection: false, maxSpoolCount: 10))
        {
            var batch = await verifyStore.PeekBatchAsync(5);
            var record = Assert.Single(batch);
            Assert.Equal(new byte[] { 0x11, 0x22 }, record.Body.ToArray());
        }

        var ownedConn = new SqliteConnection("Data Source=:memory:");
        await using (var ownedStore = new SqliteGemSpoolStore(() => ownedConn, ownsConnection: true, maxSpoolCount: 10))
        {
            Assert.True(await ownedStore.EnqueueAsync(5, 1, new byte[] { 0x33 }));
        }

        Assert.Equal(System.Data.ConnectionState.Closed, ownedConn.State);
    }
}
