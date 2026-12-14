namespace Kable.Hsms.Tests.Secs1;

using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Common.Testing.Traits;
using Kable.Exceptions;
using Kable.Hsms.Secs1;
using Kable.Hsms.Secs2;
using Kable.Testing.Faults;
using Microsoft.Extensions.Time.Testing;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Integration)]
public sealed class Secs1TimersAndFaultsTests
{
    [Fact]
    public async Task T1InterCharacterTimeout_MidBlockStall_SendsNakAndRaisesProtocolError()
    {
        var clock = new FakeTimeProvider();
        await using var context = new FaultInjectionConnectionContext();
        await using var session = new Secs1Session(context, new Secs1Options
        {
            DeviceId = 1,
            IsMaster = true,
            T1InterCharacterTimeout = TimeSpan.FromMilliseconds(500),
            TimeProvider = clock
        });

        var errors = new ConcurrentQueue<Secs1ProtocolErrorEventArgs>();
        session.ProtocolError += (_, e) => errors.Enqueue(e);
        await session.StartAsync();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await context.WriteInboundAsync(new[] { Secs1BlockCodec.Enq }, cts.Token);
        (await Secs1SessionTests.ReadByteAsync(context.PeerInput, cts.Token)).ShouldBe(Secs1BlockCodec.Eot);

        var header = new Secs1BlockHeader(true, 1, false, 1, 1, true, 1, 0x1001u);
        byte[] block = Secs1BlockCodec.EncodeBlockToArray(header, Secs2Encoder.Encode(SecsItem.A("T1")));
        await context.WriteInboundAsync(block.AsMemory(0, 6), cts.Token);

        await Task.Delay(30, cts.Token);
        clock.Advance(TimeSpan.FromMilliseconds(500));

        (await Secs1SessionTests.ReadByteAsync(context.PeerInput, cts.Token)).ShouldBe(Secs1BlockCodec.Nak);
        errors.ShouldContain(e => e.Kind == Secs1ProtocolErrorKind.T1InterCharacterTimeout);
    }

    [Theory]
    [InlineData("WaitEot")]
    [InlineData("WaitAck")]
    public async Task T2ProtocolTimeout_WaitEotOrWaitAck_ExpiresAndExhaustsRetries(string stage)
    {
        var clock = new FakeTimeProvider();
        await using var context = new FaultInjectionConnectionContext();
        await using var session = new Secs1Session(context, new Secs1Options
        {
            DeviceId = 2,
            IsMaster = true,
            T2ProtocolTimeout = TimeSpan.FromSeconds(10),
            RetryLimit = 1,
            TimeProvider = clock
        });

        var errors = new ConcurrentQueue<Secs1ProtocolErrorEventArgs>();
        session.ProtocolError += (_, e) => errors.Enqueue(e);
        await session.StartAsync();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var sendTask = session.SendPrimaryAsync(1, 1, SecsItem.A("T2"), replyExpected: false, ct: cts.Token);

        for (int attempt = 0; attempt < 2; attempt++)
        {
            (await Secs1SessionTests.ReadByteAsync(context.PeerInput, cts.Token)).ShouldBe(Secs1BlockCodec.Enq);
            if (string.Equals(stage, "WaitAck", StringComparison.Ordinal))
            {
                await context.WriteInboundAsync(new[] { Secs1BlockCodec.Eot }, cts.Token);
                _ = await Secs1SessionTests.ReadBlockAsync(context.PeerInput, cts.Token);
            }

            await Task.Delay(25, cts.Token);
            clock.Advance(TimeSpan.FromSeconds(10));
        }

        var ex = await Should.ThrowAsync<Secs1Exception>(() => sendTask);
        ex.ErrorKind.ShouldBe(Secs1ProtocolErrorKind.RetryLimitExceeded);
        errors.ShouldContain(e => e.Kind == Secs1ProtocolErrorKind.T2ProtocolTimeout);
    }

    [Fact]
    public async Task T3ReplyTimeout_NoSecondaryReply_ThrowsDeviceTimeoutException()
    {
        var clock = new FakeTimeProvider();
        await using var context = new FaultInjectionConnectionContext();
        await using var session = new Secs1Session(context, new Secs1Options
        {
            DeviceId = 4,
            IsMaster = true,
            T3ReplyTimeout = TimeSpan.FromSeconds(45),
            TimeProvider = clock
        });

        var errors = new ConcurrentQueue<Secs1ProtocolErrorEventArgs>();
        session.ProtocolError += (_, e) => errors.Enqueue(e);
        await session.StartAsync();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var sendTask = session.SendPrimaryAsync(1, 1, SecsItem.A("WAIT"), replyExpected: true, ct: cts.Token);

        (await Secs1SessionTests.ReadByteAsync(context.PeerInput, cts.Token)).ShouldBe(Secs1BlockCodec.Enq);
        await context.WriteInboundAsync(new[] { Secs1BlockCodec.Eot }, cts.Token);
        _ = await Secs1SessionTests.ReadBlockAsync(context.PeerInput, cts.Token);
        await context.WriteInboundAsync(new[] { Secs1BlockCodec.Ack }, cts.Token);

        await Task.Delay(30, cts.Token);
        sendTask.IsCompleted.ShouldBeFalse();

        clock.Advance(TimeSpan.FromSeconds(44));
        await Task.Delay(25, cts.Token);
        sendTask.IsCompleted.ShouldBeFalse();

        clock.Advance(TimeSpan.FromSeconds(1));
        await Should.ThrowAsync<DeviceTimeoutException>(() => sendTask);
        errors.ShouldContain(e => e.Kind == Secs1ProtocolErrorKind.T3ReplyTimeout);
    }

    [Fact]
    public async Task T4InterBlockTimeout_StalledSecondBlock_DiscardsPartialAssembly()
    {
        var clock = new FakeTimeProvider();
        await using var context = new FaultInjectionConnectionContext();
        await using var session = new Secs1Session(context, new Secs1Options
        {
            DeviceId = 5,
            IsMaster = true,
            T4InterBlockTimeout = TimeSpan.FromSeconds(45),
            TimeProvider = clock
        });

        var errors = new ConcurrentQueue<Secs1ProtocolErrorEventArgs>();
        int primaryCount = 0;
        session.ProtocolError += (_, e) => errors.Enqueue(e);
        session.PrimaryMessageReceived += (_, _) => Interlocked.Increment(ref primaryCount);
        await session.StartAsync();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await context.WriteInboundAsync(new[] { Secs1BlockCodec.Enq }, cts.Token);
        (await Secs1SessionTests.ReadByteAsync(context.PeerInput, cts.Token)).ShouldBe(Secs1BlockCodec.Eot);

        var block1Header = new Secs1BlockHeader(true, 5, false, 6, 11, EBit: false, BlockNumber: 1, SystemBytes: 0x4444u);
        byte[] block1 = Secs1BlockCodec.EncodeBlockToArray(block1Header, new byte[244]);
        await context.WriteInboundAsync(block1, cts.Token);
        (await Secs1SessionTests.ReadByteAsync(context.PeerInput, cts.Token)).ShouldBe(Secs1BlockCodec.Ack);

        await Task.Delay(30, cts.Token);
        clock.Advance(TimeSpan.FromSeconds(45));
        await WaitUntilAsync(() => errors.Any(e => e.Kind == Secs1ProtocolErrorKind.T4InterBlockTimeout));

        errors.ShouldContain(e => e.Kind == Secs1ProtocolErrorKind.T4InterBlockTimeout);
        Volatile.Read(ref primaryCount).ShouldBe(0);
    }

    [Fact]
    public async Task DribbleFaultPlan_SingleByteChunks_CompletesMultiBlockTransfer()
    {
        var dribble = new DribbleFaultPlan(chunkSize: 1, yieldBetweenChunks: false);
        await using var context = new FaultInjectionConnectionContext(dribble);
        await using var session = new Secs1Session(context, new Secs1Options
        {
            DeviceId = 8,
            IsMaster = true,
            T1InterCharacterTimeout = TimeSpan.FromSeconds(5),
            T2ProtocolTimeout = TimeSpan.FromSeconds(5)
        });

        var received = new TaskCompletionSource<Kable.Hsms.Protocol.HsmsMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        session.PrimaryMessageReceived += (_, msg) => received.TrySetResult(msg);
        await session.StartAsync();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        byte[] largeBody = Enumerable.Range(0, 600).Select(i => (byte)(i & 0xFF)).ToArray();
        var blocks = Secs1BlockCodec.SegmentMessage(
            Kable.Hsms.Protocol.HsmsMessage.CreateData(8, 2, 21, false, 0x5555u, largeBody),
            rBit: true);

        foreach (var blk in blocks)
        {
            await context.WriteInboundAsync(new[] { Secs1BlockCodec.Enq }, cts.Token);
            (await Secs1SessionTests.ReadByteAsync(context.PeerInput, cts.Token)).ShouldBe(Secs1BlockCodec.Eot);
            await context.WriteInboundAsync(Secs1BlockCodec.EncodeBlockToArray(blk.Header, blk.Payload.Span), cts.Token);
            (await Secs1SessionTests.ReadByteAsync(context.PeerInput, cts.Token)).ShouldBe(Secs1BlockCodec.Ack);
        }

        var msg = await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
        msg.Body.ToArray().ShouldBe(largeBody);
        dribble.InboundChunksEmitted.ShouldBeGreaterThan(600);
    }

    [Fact]
    public async Task CorruptByteFaultPlan_InboundCorruption_TriggersNakAndPeerRetryRecovers()
    {
        var corruptPlan = new CorruptByteFaultPlan(FaultDirection.Inbound, targetByteIndex: 6, maxCorruptions: 1);
        await using var context = new FaultInjectionConnectionContext(corruptPlan);
        await using var session = new Secs1Session(context, new Secs1Options
        {
            DeviceId = 9,
            IsMaster = true,
            RetryLimit = 3
        });

        var errors = new ConcurrentQueue<Secs1ProtocolErrorEventArgs>();
        var received = new TaskCompletionSource<Kable.Hsms.Protocol.HsmsMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        session.ProtocolError += (_, e) => errors.Enqueue(e);
        session.PrimaryMessageReceived += (_, msg) => received.TrySetResult(msg);
        await session.StartAsync();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var header = new Secs1BlockHeader(true, 9, false, 1, 1, true, 1, 0x8888u);
        byte[] wire = Secs1BlockCodec.EncodeBlockToArray(header, Secs2Encoder.Encode(SecsItem.A("RECOVER")));

        // First attempt: corrupted in flight -> session replies NAK
        await context.WriteInboundAsync(new[] { Secs1BlockCodec.Enq }, cts.Token);
        (await Secs1SessionTests.ReadByteAsync(context.PeerInput, cts.Token)).ShouldBe(Secs1BlockCodec.Eot);
        await context.WriteInboundAsync(wire, cts.Token);
        (await Secs1SessionTests.ReadByteAsync(context.PeerInput, cts.Token)).ShouldBe(Secs1BlockCodec.Nak);

        // Second attempt: clean -> session replies ACK and delivers message
        await context.WriteInboundAsync(new[] { Secs1BlockCodec.Enq }, cts.Token);
        (await Secs1SessionTests.ReadByteAsync(context.PeerInput, cts.Token)).ShouldBe(Secs1BlockCodec.Eot);
        await context.WriteInboundAsync(wire, cts.Token);
        (await Secs1SessionTests.ReadByteAsync(context.PeerInput, cts.Token)).ShouldBe(Secs1BlockCodec.Ack);

        var msg = await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
        msg.DecodeBody()!.GetString().ShouldBe("RECOVER");
        corruptPlan.CorruptionsApplied.ShouldBe(1);
        errors.ShouldContain(e => e.Kind == Secs1ProtocolErrorKind.ChecksumMismatch);
    }

    private static async Task WaitUntilAsync(Func<bool> predicate)
    {
        for (int i = 0; i < 80 && !predicate(); i++)
        {
            await Task.Delay(25);
        }
    }
}
