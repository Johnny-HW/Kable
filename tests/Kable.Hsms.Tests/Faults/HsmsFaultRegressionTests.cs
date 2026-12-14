namespace Kable.Hsms.Tests.Faults;

using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Common.Testing.Traits;
using Kable.Engine;
using Kable.Exceptions;
using Kable.Hsms.Codecs;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;
using Kable.Testing.Faults;
using Microsoft.Extensions.Time.Testing;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Integration)]
public sealed class HsmsFaultRegressionTests
{
    [Fact]
    public async Task LargeSecs2Payload_OneByteDribble_ReassemblesAndSlicesZeroCopy()
    {
        var dribble = new DribbleFaultPlan(chunkSize: 1, yieldBetweenChunks: false);
        await using var context = new FaultInjectionConnectionContext(dribble);
        var options = new HsmsOptions { SessionId = 1, T3ReplyTimeout = TimeSpan.FromSeconds(5) };
        var session = new KableSession<HsmsMessage>(new FaultInjectionConnectionFactory(context), new HsmsCodec());
        await using var client = new HsmsClient(session, options);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var peerTask = Task.Run(async () =>
        {
            var selReq = await ReadHsmsFrameAsync(context.PeerInput, cts.Token);
            selReq.Header.SType.ShouldBe(HsmsSType.SelectReq);
            await WriteHsmsFrameAsync(context, HsmsMessage.CreateSelectResponse(selReq.Header.SystemBytes, 0, 1), cts.Token);

            var dataReq = await ReadHsmsFrameAsync(context.PeerInput, cts.Token);
            byte[] largeBin = Enumerable.Range(0, 4096).Select(i => (byte)(i & 0xFF)).ToArray();
            var rsp = HsmsMessage.CreateData(1, 1, 2, false, dataReq.Header.SystemBytes,
                SecsItem.L(SecsItem.A("LARGE-WAFER"), SecsItem.Jis8("ﾛｯﾄ1"), SecsItem.B(largeBin)));
            await WriteHsmsFrameAsync(context, rsp, cts.Token);
        }, cts.Token);

        await client.ConnectAsync(cts.Token);
        var reply = await client.SendPrimaryAsync(1, 1, SecsItem.A("GET"), ct: cts.Token);
        await peerTask;

        reply.ShouldNotBeNull();
        var body = reply!.DecodeBody()!;
        body[0].GetString().ShouldBe("LARGE-WAFER");
        body[1].GetString().ShouldBe("ﾛｯﾄ1");
        body[2].Count.ShouldBe(4096);
        MemoryMarshal.TryGetArray(body[2].GetMemory(), out var seg).ShouldBeTrue();
        MemoryMarshal.TryGetArray(reply.Body, out var bodySeg).ShouldBeTrue();
        seg.Array.ShouldBeSameAs(bodySeg.Array);
        dribble.InboundChunksEmitted.ShouldBeGreaterThan(4000);
    }

    [Fact]
    public async Task CoalescedFrames_SelectAndUnsolicitedAndReply_AllDecodedCleanly()
    {
        var coalesce = new CoalesceFaultPlan(frameCount: 2, targetDirection: FaultDirection.Inbound);
        await using var context = new FaultInjectionConnectionContext(coalesce);
        var options = new HsmsOptions { SessionId = 3, T3ReplyTimeout = TimeSpan.FromSeconds(5) };
        var session = new KableSession<HsmsMessage>(new FaultInjectionConnectionFactory(context), new HsmsCodec());
        await using var client = new HsmsClient(session, options);

        var unsolicited = new ConcurrentQueue<HsmsMessage>();
        client.PrimaryMessageReceived += (_, m) => unsolicited.Enqueue(m);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var peerTask = Task.Run(async () =>
        {
            var sel = await ReadHsmsFrameAsync(context.PeerInput, cts.Token);
            // Send Select.rsp + unsolicited S6F11 as 2 separate writes so CoalesceFaultPlan merges them
            await WriteHsmsFrameAsync(context, HsmsMessage.CreateSelectResponse(sel.Header.SystemBytes, 0, 3), cts.Token);
            await Task.Delay(15, cts.Token);
            await WriteHsmsFrameAsync(context, HsmsMessage.CreateData(3, 6, 11, false, 0x9001, SecsItem.U4(55)), cts.Token);

            var dataReq = await ReadHsmsFrameAsync(context.PeerInput, cts.Token);
            await WriteHsmsFrameAsync(context, HsmsMessage.CreateData(3, 1, 2, false, dataReq.Header.SystemBytes, SecsItem.A("OK")), cts.Token);
            await Task.Delay(15, cts.Token);
            await WriteHsmsFrameAsync(context, HsmsMessage.CreateLinktestRequest(0x9002, 3), cts.Token);
        }, cts.Token);

        await client.ConnectAsync(cts.Token);
        var reply = await client.SendPrimaryAsync(1, 1, ct: cts.Token);
        await peerTask;

        reply!.DecodeBody()!.GetString().ShouldBe("OK");
        unsolicited.ShouldContain(m => m.Header.Stream == 6 && m.Header.Function == 11);
        coalesce.CoalescedFlushes.ShouldBeGreaterThanOrEqualTo(1);
    }

    [Fact]
    public async Task HalfOpenTcpReset_MidFrame_DisconnectsSessionWithDeviceDisconnectedException()
    {
        var resetPlan = HalfOpenBlackholeFaultPlan.TcpResetAfterBytes(28, FaultDirection.Inbound);
        await using var context = new FaultInjectionConnectionContext(resetPlan);
        var options = new HsmsOptions { SessionId = 1, T3ReplyTimeout = TimeSpan.FromSeconds(5) };
        var session = new KableSession<HsmsMessage>(new FaultInjectionConnectionFactory(context), new HsmsCodec());
        await using var client = new HsmsClient(session, options);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var peerTask = Task.Run(async () =>
        {
            var sel = await ReadHsmsFrameAsync(context.PeerInput, cts.Token);
            await WriteHsmsFrameAsync(context, HsmsMessage.CreateSelectResponse(sel.Header.SystemBytes, 0, 1), cts.Token);

            var req = await ReadHsmsFrameAsync(context.PeerInput, cts.Token);
            await WriteHsmsFrameAsync(context, HsmsMessage.CreateData(1, 1, 2, false, req.Header.SystemBytes, SecsItem.B(new byte[64])), cts.Token);
        }, cts.Token);

        await client.ConnectAsync(cts.Token);
        await Should.ThrowAsync<DeviceDisconnectedException>(() => client.SendPrimaryAsync(1, 1, ct: cts.Token));
        await peerTask;
        resetPlan.ResetInjected.ShouldBeTrue();
    }

    [Fact]
    public async Task StalledPartialFrame_DelayedChunkPastT8_FailsWithT8ProtocolViolation()
    {
        var clock = new FakeTimeProvider();
        await using var context = new FaultInjectionConnectionContext();
        var codec = new HsmsCodec(t8NetworkIntercharacterTimeout: TimeSpan.FromSeconds(5), timeProvider: clock);
        var options = new HsmsOptions
        {
            SessionId = 2,
            T3ReplyTimeout = TimeSpan.FromSeconds(5),
            T8NetworkIntercharacterTimeout = TimeSpan.FromSeconds(5),
            TimeProvider = clock
        };
        var session = new KableSession<HsmsMessage>(new FaultInjectionConnectionFactory(context), codec);
        await using var client = new HsmsClient(session, options);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var peerTask = Task.Run(async () =>
        {
            var sel = await ReadHsmsFrameAsync(context.PeerInput, cts.Token);
            await WriteHsmsFrameAsync(context, HsmsMessage.CreateSelectResponse(sel.Header.SystemBytes, 0, 2), cts.Token);

            var req = await ReadHsmsFrameAsync(context.PeerInput, cts.Token);
            byte[] fullReply = EncodeFrame(HsmsMessage.CreateData(2, 1, 2, false, req.Header.SystemBytes, SecsItem.A("T8")));
            await context.WriteInboundAsync(fullReply.AsMemory(0, 10), cts.Token);
            await Task.Delay(50, cts.Token);
            clock.Advance(TimeSpan.FromSeconds(6));
            await context.WriteInboundAsync(fullReply.AsMemory(10), cts.Token);
        }, cts.Token);

        await client.ConnectAsync(cts.Token);
        await Should.ThrowAsync<KableException>(() => client.SendPrimaryAsync(1, 1, ct: cts.Token));
        await peerTask;
    }

    private static byte[] EncodeFrame(HsmsMessage msg)
    {
        var writer = new ArrayBufferWriter<byte>();
        new HsmsCodec().Encode(msg, writer);
        return writer.WrittenSpan.ToArray();
    }

    private static ValueTask WriteHsmsFrameAsync(FaultInjectionConnectionContext ctx, HsmsMessage msg, CancellationToken ct)
        => ctx.WriteInboundAsync(EncodeFrame(msg), ct);

    private static async Task<HsmsMessage> ReadHsmsFrameAsync(PipeReader reader, CancellationToken ct)
    {
        var codec = new HsmsCodec();
        while (true)
        {
            var result = await reader.ReadAsync(ct);
            var buffer = result.Buffer;
            if (codec.TryDecode(ref buffer, out var msg))
            {
                reader.AdvanceTo(buffer.Start);
                return msg;
            }

            reader.AdvanceTo(buffer.Start, buffer.End);
            if (result.IsCompleted)
            {
                throw new InvalidOperationException("Pipe completed before HSMS frame arrived.");
            }
        }
    }
}
