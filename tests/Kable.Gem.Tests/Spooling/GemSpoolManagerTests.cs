namespace Kable.Gem.Tests.Spooling;

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Abstractions;
using Kable.Gem.Spooling;
using Kable.Gem.States;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;
using Xunit;

public sealed class GemSpoolManagerTests
{
    [Theory]
    [InlineData((byte)6, (byte)11, true)]
    [InlineData((byte)6, (byte)13, true)]
    [InlineData((byte)6, (byte)15, false)]
    [InlineData((byte)5, (byte)1, true)]
    [InlineData((byte)5, (byte)3, true)]
    [InlineData((byte)5, (byte)2, false)]
    [InlineData((byte)1, (byte)1, false)]
    [InlineData((byte)0, (byte)0, false)]
    [InlineData((byte)6, (byte)0, false)]
    public void S2F43_ConfiguresStreamAndFunctionFilters_MatchesExpectedShouldSpool(
        byte stream,
        byte function,
        bool expectedShouldSpool)
    {
        var store = new InMemoryGemSpoolStore();
        var sm = new GemStateMachine();
        var manager = new GemSpoolManager(store, sm);

        var s2f43 = SecsItem.L(
            SecsItem.L(SecsItem.U1(6), SecsItem.L(SecsItem.U1(11), SecsItem.U1(13))),
            SecsItem.L(SecsItem.U1(5), SecsItem.L()));

        var s2f44 = manager.HandleS2F43(s2f43);

        Assert.Equal(SecsItemFormat.List, s2f44.Format);
        Assert.Equal((byte)0, s2f44[0].GetBytes()[0]);
        Assert.Equal(0, s2f44[1].Count);
        Assert.Equal(expectedShouldSpool, manager.ShouldSpool(stream, function));
    }

    [Fact]
    public void S2F43_RejectsStream1AndSecondaryFunctions_PreservingPreviousFilter()
    {
        var store = new InMemoryGemSpoolStore();
        var sm = new GemStateMachine();
        var manager = new GemSpoolManager(store, sm);

        manager.HandleS2F43(SecsItem.L(SecsItem.L(SecsItem.U1(6), SecsItem.L(SecsItem.U1(11)))));
        Assert.True(manager.ShouldSpool(6, 11));

        var invalid = SecsItem.L(
            SecsItem.L(SecsItem.U1(1), SecsItem.L(SecsItem.U1(1))),
            SecsItem.L(SecsItem.U1(6), SecsItem.L(SecsItem.U1(12))));

        var reply = manager.HandleS2F43(invalid);
        Assert.Equal((byte)1, reply[0].GetBytes()[0]);
        Assert.Equal(2, reply[1].Count);
        Assert.Equal((byte)1, reply[1][0][0].GetU1());
        Assert.Equal((byte)1, reply[1][0][1].GetU1());
        Assert.Equal((byte)6, reply[1][1][0].GetU1());
        Assert.Equal((byte)4, reply[1][1][1].GetU1());
        Assert.Equal((byte)12, reply[1][1][2][0].GetU1());

        Assert.True(manager.ShouldSpool(6, 11));
    }

    [Fact]
    public async Task TransmitSpoolAsync_SupportsMaxSpoolTransmitPartialAndCompletion()
    {
        await using var store = new InMemoryGemSpoolStore();
        var sm = new GemStateMachine();
        var manager = new GemSpoolManager(store, sm);
        manager.HandleS2F43(SecsItem.L(SecsItem.L(SecsItem.U1(6), SecsItem.L())));

        Assert.True(await manager.EnqueueSpoolMessageAsync(6, 11, new byte[] { 1 }));
        Assert.True(await manager.EnqueueSpoolMessageAsync(6, 11, new byte[] { 2 }));
        Assert.True(await manager.EnqueueSpoolMessageAsync(6, 11, new byte[] { 3 }));
        Assert.Equal(GemSpoolState.Active, sm.SpoolState);

        var sent = new List<byte>();
        int firstPass = await manager.TransmitSpoolAsync((rec, _) =>
        {
            sent.Add(rec.Body.Span[0]);
            return Task.FromResult(true);
        }, maxTransmit: 2, CancellationToken.None);

        Assert.Equal(2, firstPass);
        Assert.Equal([1, 2], sent);
        Assert.Equal(GemSpoolState.Active, sm.SpoolState);

        int secondPass = await manager.TransmitSpoolAsync((rec, _) =>
        {
            sent.Add(rec.Body.Span[0]);
            return Task.FromResult(true);
        }, maxTransmit: 0, CancellationToken.None);

        Assert.Equal(1, secondPass);
        Assert.Equal([1, 2, 3], sent);
        Assert.Equal(GemSpoolState.Inactive, sm.SpoolState);
    }

    [Theory]
    [InlineData((byte)0, false, GemSpoolManager.RsdaEmpty)]
    [InlineData((byte)0, true, GemSpoolManager.RsdaOk)]
    [InlineData((byte)1, true, GemSpoolManager.RsdaOk)]
    public async Task S6F23_TransmitAndPurge_ReturnsExpectedRsdaCodes(
        byte rsdaCode,
        bool enqueueMessages,
        byte expectedReplyCode)
    {
        await using var store = new InMemoryGemSpoolStore();
        var sm = new GemStateMachine();
        var manager = new GemSpoolManager(store, sm);
        manager.HandleS2F43(SecsItem.L(SecsItem.L(SecsItem.U1(6), SecsItem.L(SecsItem.U1(11)))));

        if (enqueueMessages)
        {
            await manager.EnqueueSpoolMessageAsync(6, 11, new byte[] { 10 });
            await manager.EnqueueSpoolMessageAsync(6, 11, new byte[] { 20 });
            Assert.Equal(GemSpoolState.Active, sm.SpoolState);
        }

        var sent = new List<byte>();
        var reply = await manager.HandleS6F23Async(
            SecsItem.U1(rsdaCode),
            (rec, _) =>
            {
                sent.Add(rec.Body.Span[0]);
                return Task.FromResult(true);
            });

        Assert.Equal(expectedReplyCode, reply.GetBytes()[0]);
        await manager.WaitForTransmitIdleAsync();
        Assert.Equal(GemSpoolState.Inactive, sm.SpoolState);
        Assert.Equal(0, (await store.GetStatsAsync()).Count);
        Assert.Equal(enqueueMessages && rsdaCode == 0 ? [10, 20] : Array.Empty<byte>(), sent);
    }

    [Fact]
    public async Task InitializeAsync_DetectsPersistedSqliteSpoolRowsOnStartup()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "kable-gem-mgr-tests", Guid.NewGuid().ToString("N"));
        string dbPath = Path.Combine(tempDir, "spool.db");
        try
        {
            await using (var store1 = new SqliteGemSpoolStore(dbPath))
            {
                await store1.EnqueueAsync(6, 11, new byte[] { 0x42 });
            }

            await using var store2 = new SqliteGemSpoolStore(dbPath);
            var sm = new GemStateMachine();
            var manager = new GemSpoolManager(store2, sm);

            var stats = await manager.InitializeAsync();
            Assert.Equal(1, stats.Count);
            Assert.Equal(GemSpoolState.Active, sm.SpoolState);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Theory]
    [InlineData((byte)1, (byte)13, (byte)1)]
    [InlineData((byte)6, (byte)12, (byte)2)]
    [InlineData((byte)7, (byte)1, (byte)3)]
    public async Task EnqueueSpoolMessageAsync_IgnoresUnconfiguredOrStream1Messages(
        byte stream,
        byte function,
        byte payload)
    {
        await using var store = new InMemoryGemSpoolStore();
        var sm = new GemStateMachine();
        var manager = new GemSpoolManager(store, sm);
        manager.HandleS2F43(SecsItem.L(SecsItem.L(SecsItem.U1(6), SecsItem.L(SecsItem.U1(11)))));

        Assert.False(await manager.EnqueueSpoolMessageAsync(stream, function, new byte[] { payload }));
        Assert.Equal(GemSpoolState.Inactive, sm.SpoolState);
        Assert.Equal(0, (await store.GetStatsAsync()).Count);
    }

    [Fact]
    public async Task TransmitSpoolAsync_SenderFailureMidBatch_PreservesRemainingOrderedRecords()
    {
        await using var store = new InMemoryGemSpoolStore();
        var sm = new GemStateMachine();
        var manager = new GemSpoolManager(store, sm);
        manager.HandleS2F43(SecsItem.L(SecsItem.L(SecsItem.U1(6), SecsItem.L(SecsItem.U1(11)))));

        await manager.EnqueueSpoolMessageAsync(6, 11, SecsItem.A("MSG-1"));
        await manager.EnqueueSpoolMessageAsync(6, 11, SecsItem.A("MSG-2"));
        await manager.EnqueueSpoolMessageAsync(6, 11, SecsItem.A("MSG-3"));

        int attempts = 0;
        int transmitted = await manager.TransmitSpoolAsync((_, _) =>
        {
            attempts++;
            return Task.FromResult(attempts == 1);
        });

        Assert.Equal(1, transmitted);
        Assert.Equal(GemSpoolState.Active, sm.SpoolState);
        var remaining = await store.PeekBatchAsync(10);
        Assert.Equal(2, remaining.Count);
        Assert.Equal("MSG-2", Secs2Decoder.Decode(remaining[0].Body).GetString());
        Assert.Equal("MSG-3", Secs2Decoder.Decode(remaining[1].Body).GetString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InvalidSpoolPayloads_ThrowFormatException(bool isS2F43)
    {
        await using var store = new InMemoryGemSpoolStore();
        var sm = new GemStateMachine();
        var manager = new GemSpoolManager(store, sm);

        if (isS2F43)
        {
            Assert.Throws<FormatException>(() => manager.HandleS2F43(SecsItem.A("bad")));
        }
        else
        {
            await Assert.ThrowsAsync<FormatException>(() => manager.HandleS6F23Async(SecsItem.U1(9)));
        }
    }

    [Fact]
    public async Task S6F23_WhileTransmitting_ReturnsBusy_AndMessageOverloadsSucceed()
    {
        await using var store = new InMemoryGemSpoolStore();
        var sm = new GemStateMachine();
        var manager = new GemSpoolManager(store, sm);
        manager.HandleS2F43(SecsItem.L(SecsItem.L(SecsItem.U1(6), SecsItem.L(SecsItem.U1(11)))));
        await manager.EnqueueSpoolMessageAsync(6, 11, new byte[] { 1 });

        var enteredSend = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSend = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        Task<int> txTask = manager.TransmitSpoolAsync(async (_, _) =>
        {
            enteredSend.SetResult();
            await releaseSend.Task;
            return true;
        });

        await enteredSend.Task;
        SecsItem busyReply = await manager.HandleS6F23Async(SecsItem.U1(0));
        Assert.Equal(GemSpoolManager.RsdaBusy, busyReply.GetBytes()[0]);

        releaseSend.SetResult();
        Assert.Equal(1, await txTask);

        var s2f43Msg = HsmsMessage.CreateData(1, 2, 43, true, 10, SecsItem.L());
        SecsItem? s2f44Reply = await manager.HandleS2F43Async(s2f43Msg);
        Assert.NotNull(s2f44Reply);
        Assert.Equal(GemSpoolManager.RspackOk, s2f44Reply![0].GetBytes()[0]);

        var s6f23Msg = HsmsMessage.CreateData(1, 6, 23, true, 11, SecsItem.U1(0));
        SecsItem? s6f24Reply = await manager.HandleS6F23Async(s6f23Msg);
        Assert.NotNull(s6f24Reply);
        Assert.Equal(GemSpoolManager.RsdaEmpty, s6f24Reply!.GetBytes()[0]);
    }
}
