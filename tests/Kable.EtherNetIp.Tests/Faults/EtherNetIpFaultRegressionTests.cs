namespace Kable.EtherNetIp.Tests.Faults;

using System;
using System.Buffers;
using System.Buffers.Binary;
using System.IO.Pipelines;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Common.Testing.Traits;
using Kable.Core.Plc;
using Kable.Engine;
using Kable.EtherNetIp.Codecs;
using Kable.EtherNetIp.Protocol;
using Kable.Exceptions;
using Kable.Testing.Faults;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Integration)]
public sealed class EtherNetIpFaultRegressionTests
{
    [Fact]
    public async Task FragmentedSymbolicTagRead_OneByteDribble_HandlesPartialTransfer0x06()
    {
        var dribble = new DribbleFaultPlan(chunkSize: 1, yieldBetweenChunks: false);
        await using var context = new FaultInjectionConnectionContext(dribble);
        var session = new KableSession<EipFrame>(new FaultInjectionConnectionFactory(context), new EtherNetIpCodec());
        var options = new EtherNetIpOptions { MaxConnectionSize = 128, Timeout = TimeSpan.FromSeconds(5) };
        await using var client = new EtherNetIpClient(session, options);

        byte[] expectedBlob = Enumerable.Range(0, 150).Select(i => (byte)(i ^ 0x5A)).ToArray();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var peerTask = Task.Run(async () =>
        {
            var reg = await ReadEipFrameAsync(context.PeerInput, cts.Token);
            await WriteEipFrameAsync(context, new EipFrame(
                reg.Header with { Length = 4, SessionHandle = 0x1001, Status = 0 },
                new byte[] { 0x01, 0x00, 0x00, 0x00 }), cts.Token);

            // First ReadTag (0x4C) -> Partial Transfer (0x06) with first 60 bytes
            var read1 = await ReadEipFrameAsync(context.PeerInput, cts.Token);
            byte[] chunk1 = BuildTagReply((byte)CipServiceCode.ReadTag, CipProtocol.PartialTransferStatus, CipTagValueSerializer.TypeUsint, expectedBlob.AsSpan(0, 60));
            await WriteEipFrameAsync(context, EipFrame.CreateSendRRData(0x1001, CipProtocol.BuildSendRRDataPayload(chunk1), read1.Header.SenderContext), cts.Token);

            // Second ReadTagFragmented (0x52) -> Partial Transfer (0x06) with next 60 bytes
            var read2 = await ReadEipFrameAsync(context.PeerInput, cts.Token);
            byte[] chunk2 = BuildTagReply((byte)CipServiceCode.ReadTagFragmented, CipProtocol.PartialTransferStatus, CipTagValueSerializer.TypeUsint, expectedBlob.AsSpan(60, 60));
            await WriteEipFrameAsync(context, EipFrame.CreateSendRRData(0x1001, CipProtocol.BuildSendRRDataPayload(chunk2), read2.Header.SenderContext), cts.Token);

            // Final ReadTagFragmented (0x52) -> Success (0x00) with remaining 30 bytes
            var read3 = await ReadEipFrameAsync(context.PeerInput, cts.Token);
            byte[] chunk3 = BuildTagReply((byte)CipServiceCode.ReadTagFragmented, 0x00, CipTagValueSerializer.TypeUsint, expectedBlob.AsSpan(120, 30));
            await WriteEipFrameAsync(context, EipFrame.CreateSendRRData(0x1001, CipProtocol.BuildSendRRDataPayload(chunk3), read3.Header.SenderContext), cts.Token);
        }, cts.Token);

        await client.ConnectAsync(cts.Token);
        byte[] actual = await client.ReadTagAsync<byte[]>("Recipe.LargeBlob", cts.Token);
        await peerTask;

        actual.ShouldBe(expectedBlob);
        dribble.InboundChunksEmitted.ShouldBeGreaterThan(150);
    }

    [Fact]
    public async Task CoalescedReplies_UnconnectedSendRoutePathAndMultipleService_DecodesCleanly()
    {
        var coalesce = new CoalesceFaultPlan(frameCount: 2, targetDirection: FaultDirection.Inbound);
        await using var context = new FaultInjectionConnectionContext(coalesce);
        var session = new KableSession<EipFrame>(new FaultInjectionConnectionFactory(context), new EtherNetIpCodec());
        var options = new EtherNetIpOptions
        {
            RoutePath = CipRoutePath.BackplaneSlot(3),
            Timeout = TimeSpan.FromSeconds(5)
        };
        await using var client = new EtherNetIpClient(session, options);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var peerTask = Task.Run(async () =>
        {
            var reg = await ReadEipFrameAsync(context.PeerInput, cts.Token);
            await WriteEipFrameAsync(context, new EipFrame(
                reg.Header with { Length = 4, SessionHandle = 0x2002, Status = 0 },
                new byte[] { 0x01, 0x00, 0x00, 0x00 }), cts.Token);
            await Task.Delay(15, cts.Token);
            await WriteEipFrameAsync(context, EipFrame.CreateNop(senderContext: 0xFFFE), cts.Token);

            // MultipleServicePacket inside UnconnectedSend, followed by Nop so CoalesceFaultPlan merges 2 frames
            var multiReq = await ReadEipFrameAsync(context.PeerInput, cts.Token);
            byte[] sub1 = BuildTagReply((byte)CipServiceCode.ReadTag, 0x00, CipTagValueSerializer.TypeDint, new byte[] { 0x2A, 0x00, 0x00, 0x00 });
            byte[] sub2 = BuildTagReply((byte)CipServiceCode.ReadTag, 0x00, CipTagValueSerializer.TypeBool, new byte[] { 0x01 });
            byte[] multiData = BuildMultipleReplyPayload(sub1, sub2);
            byte[] multiCip = BuildRawCipSuccess((byte)CipServiceCode.MultipleServicePacket, multiData);
            await WriteEipFrameAsync(context, EipFrame.CreateSendRRData(0x2002, CipProtocol.BuildSendRRDataPayload(multiCip), multiReq.Header.SenderContext), cts.Token);
            await Task.Delay(15, cts.Token);
            await WriteEipFrameAsync(context, EipFrame.CreateNop(senderContext: 0xFFFF), cts.Token);
        }, cts.Token);

        await client.ConnectAsync(cts.Token);
        var values = await client.ReadTagsAsync(["TagA", "TagB"], cts.Token);
        await peerTask;

        values["TagA"].ShouldBe(42);
        values["TagB"].ShouldBe(true);
    }

    [Fact]
    public async Task ConnectedMessaging_LargeForwardOpenSendUnitDataClose_UnderDribble()
    {
        var dribble = new DribbleFaultPlan(chunkSize: 3, yieldBetweenChunks: false);
        await using var context = new FaultInjectionConnectionContext(dribble);
        var session = new KableSession<EipFrame>(new FaultInjectionConnectionFactory(context), new EtherNetIpCodec());
        var options = new EtherNetIpOptions
        {
            RoutePath = CipRoutePath.BackplaneSlot(1),
            UseConnectedMessaging = true,
            MaxConnectionSize = EtherNetIpOptions.LargeMaxConnectionSize,
            Timeout = TimeSpan.FromSeconds(5)
        };
        await using var client = new EtherNetIpClient(session, options);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var peerTask = Task.Run(async () =>
        {
            var reg = await ReadEipFrameAsync(context.PeerInput, cts.Token);
            await WriteEipFrameAsync(context, new EipFrame(
                reg.Header with { Length = 4, SessionHandle = 0x3003, Status = 0 },
                new byte[] { 0x01, 0x00, 0x00, 0x00 }), cts.Token);

            var open = await ReadEipFrameAsync(context.PeerInput, cts.Token);
            byte[] openBody = new byte[26];
            BinaryPrimitives.WriteUInt32LittleEndian(openBody.AsSpan(0, 4), 0x2000_0001);
            BinaryPrimitives.WriteUInt32LittleEndian(openBody.AsSpan(4, 4), 0x3000_0001);
            byte[] openReply = BuildRawCipSuccess((byte)CipServiceCode.LargeForwardOpen, openBody);
            await WriteEipFrameAsync(context, EipFrame.CreateSendRRData(0x3003, CipProtocol.BuildSendRRDataPayload(openReply), open.Header.SenderContext), cts.Token);

            var unitReq = await ReadEipFrameAsync(context.PeerInput, cts.Token);
            unitReq.Header.Command.ShouldBe(EipCommand.SendUnitData);
            byte[] tagReply = BuildTagReply((byte)CipServiceCode.ReadTag, 0x00, CipTagValueSerializer.TypeDint, new byte[] { 0x64, 0x00, 0x00, 0x00 });
            byte[] unitPayload = CipConnectionManager.BuildSendUnitDataPayload(0x2000_0001, 1, tagReply);
            await WriteEipFrameAsync(context, EipFrame.CreateSendUnitData(0x3003, unitPayload, unitReq.Header.SenderContext), cts.Token);

            var close = await ReadEipFrameAsync(context.PeerInput, cts.Token);
            byte[] closeReply = BuildRawCipSuccess((byte)CipServiceCode.ForwardClose, new byte[10]);
            await WriteEipFrameAsync(context, EipFrame.CreateSendRRData(0x3003, CipProtocol.BuildSendRRDataPayload(closeReply), close.Header.SenderContext), cts.Token);
        }, cts.Token);

        await client.ConnectAsync(cts.Token);
        (await client.ReadTagAsync<int>("Counter", cts.Token)).ShouldBe(100);
        await client.DisconnectAsync(cts.Token);
        await peerTask;
    }

    [Fact]
    public async Task Accessor_HalfOpenBlackholeAndTcpReset_SurfacesStructuredFailures()
    {
        var blackhole = HalfOpenBlackholeFaultPlan.SilentAfterFrames(1, direction: FaultDirection.Inbound);
        await using var bhContext = new FaultInjectionConnectionContext(blackhole);
        var bhSession = new KableSession<EipFrame>(new FaultInjectionConnectionFactory(bhContext), new EtherNetIpCodec());
        await using var bhClient = new EtherNetIpClient(bhSession, new EtherNetIpOptions { Timeout = TimeSpan.FromMilliseconds(120) });

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        _ = Task.Run(async () =>
        {
            var reg = await ReadEipFrameAsync(bhContext.PeerInput, cts.Token);
            await WriteEipFrameAsync(bhContext, new EipFrame(
                reg.Header with { Length = 4, SessionHandle = 0x4004, Status = 0 },
                new byte[] { 0x01, 0x00, 0x00, 0x00 }), cts.Token);
        }, cts.Token);

        await bhClient.ConnectAsync(cts.Token);
        IPlcTagAccessor bhAccessor = new EtherNetIpPlcTagAccessor(bhClient);
        var timeoutResult = await bhAccessor.TryReadAsync<int>("StalledTag", cts.Token);
        timeoutResult.IsSuccess.ShouldBeFalse();
        timeoutResult.ErrorCode.ShouldBe("EIP_TIMEOUT");

        var resetPlan = HalfOpenBlackholeFaultPlan.TcpResetAfterBytes(32, FaultDirection.Inbound);
        await using var rstContext = new FaultInjectionConnectionContext(resetPlan);
        var rstSession = new KableSession<EipFrame>(new FaultInjectionConnectionFactory(rstContext), new EtherNetIpCodec());
        await using var rstClient = new EtherNetIpClient(rstSession, new EtherNetIpOptions { Timeout = TimeSpan.FromSeconds(3) });

        _ = Task.Run(async () =>
        {
            var reg = await ReadEipFrameAsync(rstContext.PeerInput, cts.Token);
            await WriteEipFrameAsync(rstContext, new EipFrame(
                reg.Header with { Length = 4, SessionHandle = 0x5005, Status = 0 },
                new byte[] { 0x01, 0x00, 0x00, 0x00 }), cts.Token);
            var req = await ReadEipFrameAsync(rstContext.PeerInput, cts.Token);
            await WriteEipFrameAsync(rstContext, EipFrame.CreateSendRRData(0x5005, new byte[40], req.Header.SenderContext), cts.Token);
        }, cts.Token);

        await rstClient.ConnectAsync(cts.Token);
        IPlcTagAccessor rstAccessor = new EtherNetIpPlcTagAccessor(rstClient);
        var rstResult = await rstAccessor.TryReadAsync<int>("ResetTag", cts.Token);
        rstResult.IsSuccess.ShouldBeFalse();
        resetPlan.ResetInjected.ShouldBeTrue();
    }

    private static byte[] BuildTagReply(byte service, byte status, ushort dataType, ReadOnlySpan<byte> data)
    {
        byte[] buf = new byte[4 + 2 + data.Length];
        buf[0] = (byte)(service | 0x80);
        buf[2] = status;
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(4, 2), dataType);
        data.CopyTo(buf.AsSpan(6));
        return buf;
    }

    private static byte[] BuildRawCipSuccess(byte service, ReadOnlySpan<byte> data)
    {
        byte[] buf = new byte[4 + data.Length];
        buf[0] = (byte)(service | 0x80);
        data.CopyTo(buf.AsSpan(4));
        return buf;
    }

    private static byte[] BuildMultipleReplyPayload(params byte[][] subReplies)
    {
        int tableSize = 2 + (subReplies.Length * 2);
        int total = tableSize + subReplies.Sum(r => r.Length);
        byte[] buf = new byte[total];
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(0, 2), (ushort)subReplies.Length);
        int offset = tableSize;
        for (int i = 0; i < subReplies.Length; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(2 + (i * 2), 2), (ushort)offset);
            subReplies[i].CopyTo(buf.AsSpan(offset));
            offset += subReplies[i].Length;
        }
        return buf;
    }

    private static ValueTask WriteEipFrameAsync(FaultInjectionConnectionContext ctx, EipFrame frame, CancellationToken ct)
    {
        var writer = new ArrayBufferWriter<byte>();
        new EtherNetIpCodec().Encode(frame, writer);
        return ctx.WriteInboundAsync(writer.WrittenMemory, ct);
    }

    private static async Task<EipFrame> ReadEipFrameAsync(PipeReader reader, CancellationToken ct)
    {
        var codec = new EtherNetIpCodec();
        while (true)
        {
            var result = await reader.ReadAsync(ct);
            var buffer = result.Buffer;
            if (codec.TryDecode(ref buffer, out var frame))
            {
                reader.AdvanceTo(buffer.Start);
                return frame;
            }
            reader.AdvanceTo(buffer.Start, buffer.End);
            if (result.IsCompleted) throw new InvalidOperationException("Pipe completed before EIP frame arrived.");
        }
    }
}
