namespace Kable.Hsms.Tests.Secs1;

using System;
using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Common.Testing.Traits;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs1;
using Kable.Hsms.Secs2;
using Kable.Testing.Faults;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class Secs1SessionTests
{
    [Theory]
    [InlineData(16)]
    [InlineData(244)]
    [InlineData(245)]
    [InlineData(1200)]
    public async Task MasterAndSlave_MultiBlockRoundTrip_SegmentsAndReassemblesWithoutLoss(int payloadBytes)
    {
        var (hostConn, equipConn) = PairedPipeConnectionContext.CreatePair();
        await using var _hc = hostConn;
        await using var _ec = equipConn;

        await using var host = new Secs1Session(hostConn, new Secs1Options { DeviceId = 7, IsMaster = true });
        await using var equip = new Secs1Session(equipConn, new Secs1Options { DeviceId = 7, IsMaster = false });

        byte[] raw = Enumerable.Range(0, payloadBytes).Select(i => (byte)(i & 0xFF)).ToArray();
        equip.PrimaryMessageReceived += (_, msg) =>
        {
            byte[] echoed = msg.DecodeBody()!.GetBytes().ToArray();
            _ = equip.ReplyAsync(msg, SecsItem.B(echoed));
        };

        await host.StartAsync();
        await equip.StartAsync();

        var reply = await host.SendPrimaryAsync(2, 21, SecsItem.B(raw));
        reply.ShouldNotBeNull();
        reply!.Header.Stream.ShouldBe((byte)2);
        reply.Header.Function.ShouldBe((byte)22);
        reply.DecodeBody()!.GetBytes().ToArray().ShouldBe(raw);
    }

    [Theory]
    [InlineData(0, 1, false)]
    [InlineData(2, 2, true)]
    [InlineData(3, 3, true)]
    [InlineData(2, 3, false)]
    public async Task NakRetry_WithinOrOverLimit_SucceedsOrThrowsWhenExhausted(
        int retryLimit,
        int nakCount,
        bool shouldSucceed)
    {
        await using var context = new FaultInjectionConnectionContext();
        await using var session = new Secs1Session(context, new Secs1Options
        {
            DeviceId = 1,
            IsMaster = true,
            RetryLimit = retryLimit,
            T2ProtocolTimeout = TimeSpan.FromSeconds(5),
            T3ReplyTimeout = TimeSpan.FromSeconds(5)
        });

        await session.StartAsync();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var peerTask = Task.Run(async () =>
        {
            int attempts = 0;
            int maxAttempts = Math.Min(nakCount + 1, retryLimit + 1);
            while (attempts < maxAttempts)
            {
                byte bid = await ReadByteAsync(context.PeerInput, cts.Token);
                bid.ShouldBe(Secs1BlockCodec.Enq);
                await context.WriteInboundAsync(new[] { Secs1BlockCodec.Eot }, cts.Token);

                var (header, _) = await ReadBlockAsync(context.PeerInput, cts.Token);
                attempts++;

                if (attempts <= nakCount)
                {
                    await context.WriteInboundAsync(new[] { Secs1BlockCodec.Nak }, cts.Token);
                }
                else
                {
                    await context.WriteInboundAsync(new[] { Secs1BlockCodec.Ack }, cts.Token);
                    await SendReplyBlockAsync(context, header, SecsItem.A("OK"), cts.Token);
                    break;
                }
            }
        }, cts.Token);

        if (shouldSucceed)
        {
            var reply = await session.SendPrimaryAsync(1, 1, SecsItem.A("PING"), ct: cts.Token);
            reply.ShouldNotBeNull();
            reply!.DecodeBody()!.GetString().ShouldBe("OK");
        }
        else
        {
            var ex = await Should.ThrowAsync<Secs1Exception>(() =>
                session.SendPrimaryAsync(1, 1, SecsItem.A("PING"), ct: cts.Token));
            ex.ErrorKind.ShouldBe(Secs1ProtocolErrorKind.RetryLimitExceeded);
        }

        await peerTask;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EnqContention_MasterAndSlave_YieldsToSlaveAndCompletesBothMessages(bool isLocalMaster)
    {
        await using var context = new FaultInjectionConnectionContext();
        await using var session = new Secs1Session(context, new Secs1Options
        {
            DeviceId = 3,
            IsMaster = isLocalMaster,
            T2ProtocolTimeout = TimeSpan.FromSeconds(5),
            T3ReplyTimeout = TimeSpan.FromSeconds(5)
        });

        var primaryReceived = new TaskCompletionSource<HsmsMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        session.PrimaryMessageReceived += (_, msg) => primaryReceived.TrySetResult(msg);
        await session.StartAsync();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var sendTask = session.SendPrimaryAsync(1, 13, SecsItem.A("LOCAL"), replyExpected: false, ct: cts.Token);

        // Read local session's ENQ and immediately inject peer's simultaneous ENQ
        byte localEnq = await ReadByteAsync(context.PeerInput, cts.Token);
        localEnq.ShouldBe(Secs1BlockCodec.Enq);
        await context.WriteInboundAsync(new[] { Secs1BlockCodec.Enq }, cts.Token);

        var peerHeader = new Secs1BlockHeader(!isLocalMaster, 3, false, 6, 11, true, 1, 0x7777_0001u);
        byte[] peerWire = Secs1BlockCodec.EncodeBlockToArray(peerHeader, Secs2Encoder.Encode(SecsItem.A("PEER")));

        if (isLocalMaster)
        {
            // Master must yield by sending EOT, receive Slave's block, send ACK, then re-bid with ENQ.
            (await ReadByteAsync(context.PeerInput, cts.Token)).ShouldBe(Secs1BlockCodec.Eot);
            await context.WriteInboundAsync(peerWire, cts.Token);
            (await ReadByteAsync(context.PeerInput, cts.Token)).ShouldBe(Secs1BlockCodec.Ack);

            (await ReadByteAsync(context.PeerInput, cts.Token)).ShouldBe(Secs1BlockCodec.Enq);
            await context.WriteInboundAsync(new[] { Secs1BlockCodec.Eot }, cts.Token);
            var (localHeader, localPayload) = await ReadBlockAsync(context.PeerInput, cts.Token);
            localHeader.Stream.ShouldBe((byte)1);
            localHeader.Function.ShouldBe((byte)13);
            Secs2Decoder.Decode(localPayload).GetString().ShouldBe("LOCAL");
            await context.WriteInboundAsync(new[] { Secs1BlockCodec.Ack }, cts.Token);
        }
        else
        {
            // Slave wins contention: ignores Master's ENQ and waits for Master's EOT, sends block, receives ACK, then receives Master's block.
            await context.WriteInboundAsync(new[] { Secs1BlockCodec.Eot }, cts.Token);
            var (localHeader, _) = await ReadBlockAsync(context.PeerInput, cts.Token);
            localHeader.Stream.ShouldBe((byte)1);
            localHeader.Function.ShouldBe((byte)13);
            await context.WriteInboundAsync(new[] { Secs1BlockCodec.Ack }, cts.Token);

            await context.WriteInboundAsync(new[] { Secs1BlockCodec.Enq }, cts.Token);
            (await ReadByteAsync(context.PeerInput, cts.Token)).ShouldBe(Secs1BlockCodec.Eot);
            await context.WriteInboundAsync(peerWire, cts.Token);
            (await ReadByteAsync(context.PeerInput, cts.Token)).ShouldBe(Secs1BlockCodec.Ack);
        }

        await sendTask;
        var peerMsg = await primaryReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));
        peerMsg.Header.Stream.ShouldBe((byte)6);
        peerMsg.DecodeBody()!.GetString().ShouldBe("PEER");
    }

    internal static async Task<byte> ReadByteAsync(PipeReader reader, CancellationToken ct)
    {
        while (true)
        {
            var result = await reader.ReadAsync(ct);
            if (!result.Buffer.IsEmpty)
            {
                byte value = result.Buffer.FirstSpan[0];
                reader.AdvanceTo(result.Buffer.GetPosition(1));
                return value;
            }

            reader.AdvanceTo(result.Buffer.Start, result.Buffer.End);
            if (result.IsCompleted)
            {
                throw new InvalidOperationException("Pipe completed before byte arrived.");
            }
        }
    }

    internal static async Task<(Secs1BlockHeader Header, ReadOnlyMemory<byte> Payload)> ReadBlockAsync(
        PipeReader reader,
        CancellationToken ct)
    {
        byte length = await ReadByteAsync(reader, ct);
        byte[] frame = new byte[1 + length + Secs1BlockCodec.ChecksumSize];
        frame[0] = length;
        int offset = 1;
        while (offset < frame.Length)
        {
            var result = await reader.ReadAsync(ct);
            int toCopy = Math.Min((int)result.Buffer.Length, frame.Length - offset);
            if (toCopy > 0)
            {
                foreach (var seg in result.Buffer.Slice(0, toCopy))
                {
                    seg.Span.CopyTo(frame.AsSpan(offset));
                    offset += seg.Length;
                }

                reader.AdvanceTo(result.Buffer.GetPosition(toCopy));
            }
            else
            {
                reader.AdvanceTo(result.Buffer.Start, result.Buffer.End);
            }
        }

        var status = Secs1BlockCodec.TryDecodeBlock(frame, out var header, out var payload, out _);
        status.ShouldBe(Secs1BlockDecodeStatus.Decoded);
        return (header, payload);
    }

    private static async Task SendReplyBlockAsync(
        FaultInjectionConnectionContext context,
        Secs1BlockHeader requestHeader,
        SecsItem body,
        CancellationToken ct)
    {
        await context.WriteInboundAsync(new[] { Secs1BlockCodec.Enq }, ct);
        (await ReadByteAsync(context.PeerInput, ct)).ShouldBe(Secs1BlockCodec.Eot);

        var replyHeader = new Secs1BlockHeader(
            !requestHeader.RBit,
            requestHeader.DeviceId,
            false,
            requestHeader.Stream,
            unchecked((byte)(requestHeader.Function + 1)),
            true,
            1,
            requestHeader.SystemBytes);
        byte[] wire = Secs1BlockCodec.EncodeBlockToArray(replyHeader, Secs2Encoder.Encode(body));
        await context.WriteInboundAsync(wire, ct);
        (await ReadByteAsync(context.PeerInput, ct)).ShouldBe(Secs1BlockCodec.Ack);
    }
}
