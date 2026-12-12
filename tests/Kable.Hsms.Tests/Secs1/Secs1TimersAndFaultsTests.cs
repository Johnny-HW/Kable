namespace Kable.Hsms.Tests.Secs1;

using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Kable.Exceptions;
using Kable.Hsms.Secs1;
using Kable.Hsms.Secs2;
using Kable.Testing.Faults;
using Microsoft.Extensions.Time.Testing;
using Xunit;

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
        Assert.Equal(Secs1BlockCodec.Eot, await Secs1SessionTests.ReadByteAsync(context.PeerInput, cts.Token));

        var header = new Secs1BlockHeader(true, 1, false, 1, 1, true, 1, 0x1001u);
        byte[] block = Secs1BlockCodec.EncodeBlockToArray(header, Secs2Encoder.Encode(SecsItem.A("T1")));
        await context.WriteInboundAsync(block.AsMemory(0, 6), cts.Token);

        await Task.Delay(30, cts.Token);
        clock.Advance(TimeSpan.FromMilliseconds(500));

        Assert.Equal(Secs1BlockCodec.Nak, await Secs1SessionTests.ReadByteAsync(context.PeerInput, cts.Token));
        Assert.Contains(errors, e => e.Kind == Secs1ProtocolErrorKind.T1InterCharacterTimeout);
    }

    [Theory]
    [InlineData("WaitEot")]
    [InlineData("WaitAck")]
    public async Task T2ProtocolTimeout_ExpiresAndExhaustsRetries(string stage)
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
            Assert.Equal(Secs1BlockCodec.Enq, await Secs1SessionTests.ReadByteAsync(context.PeerInput, cts.Token));
            if (string.Equals(stage, "WaitAck", StringComparison.Ordinal))
            {
                await context.WriteInboundAsync(new[] { Secs1BlockCodec.Eot }, cts.Token);
                _ = await Secs1SessionTests.ReadBlockAsync(context.PeerInput, cts.Token);
            }

            await Task.Delay(25, cts.Token);
            clock.Advance(TimeSpan.FromSeconds(10));
        }

        var ex = await Assert.ThrowsAsync<Secs1Exception>(() => sendTask);
        Assert.Equal(Secs1ProtocolErrorKind.RetryLimitExceeded, ex.ErrorKind);
        Assert.Contains(errors, e => e.Kind == Secs1ProtocolErrorKind.T2ProtocolTimeout);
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

        Assert.Equal(Secs1BlockCodec.Enq, await Secs1SessionTests.ReadByteAsync(context.PeerInput, cts.Token));
        await context.WriteInboundAsync(new[] { Secs1BlockCodec.Eot }, cts.Token);
        _ = await Secs1SessionTests.ReadBlockAsync(context.PeerInput, cts.Token);
        await context.WriteInboundAsync(new[] { Secs1BlockCodec.Ack }, cts.Token);

        await Task.Delay(30, cts.Token);
        Assert.False(sendTask.IsCompleted);

        clock.Advance(TimeSpan.FromSeconds(44));
        await Task.Delay(25, cts.Token);
        Assert.False(sendTask.IsCompleted);

        clock.Advance(TimeSpan.FromSeconds(1));
        await Assert.ThrowsAsync<DeviceTimeoutException>(() => sendTask);
        Assert.Contains(errors, e => e.Kind == Secs1ProtocolErrorKind.T3ReplyTimeout);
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
        Assert.Equal(Secs1BlockCodec.Eot, await Secs1SessionTests.ReadByteAsync(context.PeerInput, cts.Token));

        var block1Header = new Secs1BlockHeader(true, 5, false, 6, 11, EBit: false, BlockNumber: 1, SystemBytes: 0x4444u);
        byte[] block1 = Secs1BlockCodec.EncodeBlockToArray(block1Header, new byte[244]);
        await context.WriteInboundAsync(block1, cts.Token);
        Assert.Equal(Secs1BlockCodec.Ack, await Secs1SessionTests.ReadByteAsync(context.PeerInput, cts.Token));

        clock.Advance(TimeSpan.FromSeconds(45));
        await WaitUntilAsync(() => errors.Any(e => e.Kind == Secs1ProtocolErrorKind.T4InterBlockTimeout));

        Assert.Contains(errors, e => e.Kind == Secs1ProtocolErrorKind.T4InterBlockTimeout);
        Assert.Equal(0, Volatile.Read(ref primaryCount));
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
            Assert.Equal(Secs1BlockCodec.Eot, await Secs1SessionTests.ReadByteAsync(context.PeerInput, cts.Token));
            await context.WriteInboundAsync(Secs1BlockCodec.EncodeBlockToArray(blk.Header, blk.Payload.Span), cts.Token);
            Assert.Equal(Secs1BlockCodec.Ack, await Secs1SessionTests.ReadByteAsync(context.PeerInput, cts.Token));
        }

        var msg = await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(largeBody, msg.Body.ToArray());
        Assert.True(dribble.InboundChunksEmitted > 600);
    }

    [Fact]
    public async Task CorruptByteFaultPlan_InboundCorruptionTriggersNakAndPeerRetryRecovers()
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
        Assert.Equal(Secs1BlockCodec.Eot, await Secs1SessionTests.ReadByteAsync(context.PeerInput, cts.Token));
        await context.WriteInboundAsync(wire, cts.Token);
        Assert.Equal(Secs1BlockCodec.Nak, await Secs1SessionTests.ReadByteAsync(context.PeerInput, cts.Token));

        // Second attempt: clean -> session replies ACK and delivers message
        await context.WriteInboundAsync(new[] { Secs1BlockCodec.Enq }, cts.Token);
        Assert.Equal(Secs1BlockCodec.Eot, await Secs1SessionTests.ReadByteAsync(context.PeerInput, cts.Token));
        await context.WriteInboundAsync(wire, cts.Token);
        Assert.Equal(Secs1BlockCodec.Ack, await Secs1SessionTests.ReadByteAsync(context.PeerInput, cts.Token));

        var msg = await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("RECOVER", msg.DecodeBody()!.GetString());
        Assert.Equal(1, corruptPlan.CorruptionsApplied);
        Assert.Contains(errors, e => e.Kind == Secs1ProtocolErrorKind.ChecksumMismatch);
    }

    private static async Task WaitUntilAsync(Func<bool> predicate)
    {
        for (int i = 0; i < 80 && !predicate(); i++)
        {
            await Task.Delay(25);
        }
    }
}
