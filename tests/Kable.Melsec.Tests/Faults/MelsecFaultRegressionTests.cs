namespace Kable.Melsec.Tests.Faults;

using System;
using System.Threading;
using System.Threading.Tasks;
using Common.Testing.Traits;
using Kable.Core.Plc;
using Kable.Engine;
using Kable.Exceptions;
using Kable.Melsec;
using Kable.Melsec.Codecs;
using Kable.Melsec.Protocol;
using Kable.Testing.Faults;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Integration)]
public sealed class MelsecFaultRegressionTests
{
    [Theory]
    [InlineData(959, 1)]
    [InlineData(960, 1)]
    [InlineData(961, 2)]
    public async Task WordReadWrite_BoundaryChunking_SplitsAtMaxWordsPerFrame(int wordCount, int expectedFramesPerOp)
    {
        await using var ctx = new FaultInjectionConnectionContext();
        await using var responder = new MockSlmpResponder(ctx);
        var options = new MelsecOptions();
        await using var session = new KableSession<Slmp3EFrame>(new FaultInjectionConnectionFactory(ctx), new MelsecSlmpCodec());
        await using var client = new MelsecPlcClient(session, options);
        await client.ConnectAsync();

        ushort[] values = new ushort[wordCount];
        for (int i = 0; i < wordCount; i++) values[i] = (ushort)(i + 1);

        await client.WriteWordsAsync("D100", values);
        responder.ReceivedRequests.Count.ShouldBe(expectedFramesPerOp);

        ushort[] readBack = await client.ReadWordsAsync("D100", wordCount);
        responder.ReceivedRequests.Count.ShouldBe(expectedFramesPerOp * 2);
        readBack.ShouldBe(values);
    }

    [Fact]
    public async Task BitBatch_OddEvenNibbleAndChunking_RoundTrips()
    {
        await using var ctx = new FaultInjectionConnectionContext();
        await using var responder = new MockSlmpResponder(ctx);
        var options = new MelsecOptions { MaxBitsPerFrame = 8 };
        await using var session = new KableSession<Slmp3EFrame>(new FaultInjectionConnectionFactory(ctx), new MelsecSlmpCodec());
        await using var client = new MelsecPlcClient(session, options);
        await client.ConnectAsync();

        bool[] oddBits = [true, false, true, true, false, false, true, false, true, true, false];
        await client.WriteBitsAsync("M50", oddBits);
        responder.ReceivedRequests.Count.ShouldBe(2);

        bool[] actual = await client.ReadBitsAsync("M50", oddBits.Length);
        actual.ShouldBe(oddBits);

        await client.WriteBitsAsync("X1A0", [false, true, true]);
        bool[] hexBits = await client.ReadBitsAsync("X1A0", 3);
        hexBits.ShouldBe(new[] { false, true, true });
    }

    [Fact]
    public async Task Frame4E_OutOfOrderReplies_MultiplexBySerialNo()
    {
        await using var ctx = new FaultInjectionConnectionContext();
        await using var responder = new MockSlmpResponder(ctx, MelsecFrameType.Frame4E);
        var options = new MelsecOptions { FrameType = MelsecFrameType.Frame4E, Timeout = TimeSpan.FromSeconds(5) };
        await using var session = new KableSession<Slmp3EFrame>(
            new FaultInjectionConnectionFactory(ctx),
            new MelsecSlmpCodec(frameType: MelsecFrameType.Frame4E));
        await using var client = new MelsecPlcClient(session, options);
        await client.ConnectAsync();

        await client.WriteWordsAsync("D10", [0x1111, 0x2222]);
        await client.WriteWordsAsync("D20", [0xAAAA, 0xBBBB]);

        responder.SetDelay(MelsecDeviceCode.D, 10, TimeSpan.FromMilliseconds(200));
        string firstCompleted = string.Empty;

        Task<ushort[]> slowTask = TrackAsync(client.ReadWordsAsync("D10", 2), "slow");
        await Task.Delay(25);
        Task<ushort[]> fastTask = TrackAsync(client.ReadWordsAsync("D20", 2), "fast");

        ushort[][] results = await Task.WhenAll(slowTask, fastTask);
        firstCompleted.ShouldBe("fast");
        results[0].ShouldBe(new ushort[] { 0x1111, 0x2222 });
        results[1].ShouldBe(new ushort[] { 0xAAAA, 0xBBBB });

        async Task<ushort[]> TrackAsync(Task<ushort[]> task, string tag)
        {
            ushort[] val = await task;
            Interlocked.CompareExchange(ref firstCompleted, tag, string.Empty);
            return val;
        }
    }

    [Fact]
    public async Task IqRSeries_4ByteAddress_RoundTripsWordsAndBits()
    {
        await using var ctx = new FaultInjectionConnectionContext();
        await using var responder = new MockSlmpResponder(ctx, MelsecFrameType.Frame4E);
        var options = new MelsecOptions { FrameType = MelsecFrameType.Frame4E, Series = MelsecSeries.IqR };
        await using var session = new KableSession<Slmp3EFrame>(
            new FaultInjectionConnectionFactory(ctx),
            new MelsecSlmpCodec(frameType: MelsecFrameType.Frame4E));
        await using var client = new MelsecPlcClient(session, options);
        await client.ConnectAsync();

        await client.WriteWordsAsync(MelsecDeviceCode.D, 0x01020304, [0x4242, 0x4343]);
        (await client.ReadWordsAsync(MelsecDeviceCode.D, 0x01020304, 2)).ShouldBe(new ushort[] { 0x4242, 0x4343 });

        await client.WriteBitsAsync(MelsecDeviceCode.M, 0x00120000, [true, false, true]);
        bool[] iqrBits = await client.ReadBitsAsync(MelsecDeviceCode.M, 0x00120000, 3);
        iqrBits.ShouldBe(new[] { true, false, true });
        responder.ReceivedRequests[0].Subcommand.ShouldBe((ushort)0x0002);
        responder.ReceivedRequests[2].Subcommand.ShouldBe((ushort)0x0003);
    }

    [Fact]
    public async Task FaultPlans_DribbleCoalesceHalfOpenAndLateReply_BehaveAsExpected()
    {
        var dribble = new DribbleFaultPlan(chunkSize: 1);
        await using (var ctx = new FaultInjectionConnectionContext(dribble))
        await using (var responder = new MockSlmpResponder(ctx))
        await using (var session = new KableSession<Slmp3EFrame>(new FaultInjectionConnectionFactory(ctx), new MelsecSlmpCodec()))
        await using (var client = new MelsecPlcClient(session, new MelsecOptions()))
        {
            await client.ConnectAsync();
            await client.WriteWordsAsync("W1A", [0x1234, 0x5678]);
            (await client.ReadWordsAsync("W1A", 2)).ShouldBe(new ushort[] { 0x1234, 0x5678 });
            dribble.InboundChunksEmitted.ShouldBeGreaterThan(4);
        }

        var coalesce = new CoalesceFaultPlan(frameCount: 2, targetDirection: FaultDirection.Inbound);
        await using (var ctx = new FaultInjectionConnectionContext(coalesce))
        await using (var responder = new MockSlmpResponder(ctx, MelsecFrameType.Frame4E))
        await using (var session = new KableSession<Slmp3EFrame>(
            new FaultInjectionConnectionFactory(ctx),
            new MelsecSlmpCodec(frameType: MelsecFrameType.Frame4E)))
        await using (var client = new MelsecPlcClient(session, new MelsecOptions { FrameType = MelsecFrameType.Frame4E }))
        {
            await client.ConnectAsync();
            responder.SetDelay(MelsecDeviceCode.D, 2, TimeSpan.FromMilliseconds(40));
            await Task.WhenAll(
                client.WriteWordsAsync("D0", [11, 22]),
                client.WriteWordsAsync("D2", [33, 44]));
            Task<ushort[]> r1 = client.ReadWordsAsync("D0", 2);
            Task<ushort[]> r2 = client.ReadWordsAsync("D2", 2);
            ushort[][] readResults = await Task.WhenAll(r1, r2);
            coalesce.CoalescedFlushes.ShouldBeGreaterThanOrEqualTo(2);
            readResults[0].ShouldBe(new ushort[] { 11, 22 });
            readResults[1].ShouldBe(new ushort[] { 33, 44 });
        }

        var tcpReset = HalfOpenBlackholeFaultPlan.TcpResetAfterFrames(frames: 0, midFrameBytes: 4);
        await using (var ctx = new FaultInjectionConnectionContext(tcpReset))
        await using (var responder = new MockSlmpResponder(ctx))
        await using (var session = new KableSession<Slmp3EFrame>(new FaultInjectionConnectionFactory(ctx), new MelsecSlmpCodec()))
        await using (var client = new MelsecPlcClient(session, new MelsecOptions { Timeout = TimeSpan.FromSeconds(2) }))
        {
            await client.ConnectAsync();
            await Should.ThrowAsync<DeviceDisconnectedException>(() => client.ReadWordsAsync("D0", 1));
            tcpReset.ResetInjected.ShouldBeTrue();
        }

        var lateReply = new LateReplyFaultPlan(TimeSpan.FromMilliseconds(250), deliverAfterDelay: true, triggerOnWrite: 1);
        await using (var ctx = new FaultInjectionConnectionContext(lateReply))
        await using (var responder = new MockSlmpResponder(ctx, MelsecFrameType.Frame4E))
        await using (var session = new KableSession<Slmp3EFrame>(
            new FaultInjectionConnectionFactory(ctx),
            new MelsecSlmpCodec(frameType: MelsecFrameType.Frame4E)))
        await using (var client = new MelsecPlcClient(
            session,
            new MelsecOptions { FrameType = MelsecFrameType.Frame4E, Timeout = TimeSpan.FromMilliseconds(60) }))
        {
            await client.ConnectAsync();
            await Should.ThrowAsync<DeviceTimeoutException>(() => client.ReadWordsAsync("D0", 1));
            client.DefaultTimeout = TimeSpan.FromSeconds(2);
            await client.WriteWordsAsync("D1", [99]);
            (await client.ReadWordsAsync("D1", 1)).ShouldBe(new ushort[] { 99 });
        }
    }

    [Fact]
    public async Task MelsecPlcTagAccessor_ValidAndErrorTargets_ImplementsNonThrowingContract()
    {
        await using var ctx = new FaultInjectionConnectionContext();
        await using var responder = new MockSlmpResponder(ctx);
        responder.InjectError(MelsecDeviceCode.D, 999, 0xC059);
        await using var session = new KableSession<Slmp3EFrame>(new FaultInjectionConnectionFactory(ctx), new MelsecSlmpCodec());
        await using var client = new MelsecPlcClient(session, new MelsecOptions());
        await client.ConnectAsync();

        IPlcTagAccessor accessor = new MelsecPlcTagAccessor(client);
        (await accessor.TryWriteAsync("D100", 0x12345678)).IsSuccess.ShouldBeTrue();
        PlcReadResult<int> readInt = await accessor.TryReadAsync<int>("D100");
        readInt.IsSuccess.ShouldBeTrue();
        readInt.Value.ShouldBe(0x12345678);

        (await accessor.TryWriteAsync("M10", true)).IsSuccess.ShouldBeTrue();
        (await accessor.TryReadAsync<bool>("M10")).Value.ShouldBeTrue();

        PlcReadResult<byte[]> bytes = await accessor.TryReadBytesAsync("D100", 4);
        bytes.IsSuccess.ShouldBeTrue();
        bytes.Value.ShouldBe(new byte[] { 0x78, 0x56, 0x34, 0x12 });

        PlcReadResult<ushort> err = await accessor.TryReadAsync<ushort>("D999");
        err.IsSuccess.ShouldBeFalse();
        err.ErrorCode.ShouldBe("0xC059");
    }
}
