namespace Kable.Hsms.Tests.HsmsGs;

using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Common.Testing.Traits;
using Kable.Hsms.Codecs;
using Kable.Hsms.HsmsGs;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;
using Kable.Hsms.Tests.Secs1;
using Kable.Testing.Faults;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class HsmsGsTests
{
    [Fact]
    public async Task ConcurrentMultiSession_SelectDeselectAndTransactions_OperateWithoutCrossTalk()
    {
        var (activeConn, passiveConn) = PairedPipeConnectionContext.CreatePair();
        await using var _ac = activeConn;
        await using var _pc = passiveConn;

        await using var active = new HsmsGsMultiplexer(activeConn, new HsmsGsOptions { Role = HsmsGsRole.Active });
        await using var passive = new HsmsGsMultiplexer(passiveConn, new HsmsGsOptions { Role = HsmsGsRole.Passive });

        ushort[] sessionIds = [1, 2, 3];
        var activeHandles = sessionIds.Select(active.GetOrAddSession).ToArray();
        var passiveHandles = sessionIds.Select(passive.GetOrAddSession).ToArray();

        var passiveObserved = new ConcurrentDictionary<ushort, ConcurrentQueue<HsmsMessage>>();
        foreach (var ph in passiveHandles)
        {
            var q = new ConcurrentQueue<HsmsMessage>();
            passiveObserved[ph.SessionId] = q;
            ph.PrimaryMessageReceived += (_, msg) =>
            {
                q.Enqueue(msg);
                string tag = msg.DecodeBody()!.GetString();
                _ = ph.ReplyAsync(msg, SecsItem.A($"ECHO-{ph.SessionId}:{tag}"));
            };
        }

        await active.StartAsync();
        await passive.StartAsync();

        await Task.WhenAll(activeHandles.Select(h => h.SelectAsync()));
        activeHandles.ShouldAllBe(h => h.IsSelected);
        passiveHandles.ShouldAllBe(h => h.IsSelected);

        var replies = await Task.WhenAll(
            Enumerable.Range(0, 12).Select(async i =>
            {
                var h = activeHandles[i % 3];
                var rsp = await h.SendPrimaryAsync(1, 1, SecsItem.A($"REQ-{i}"));
                return (h.SessionId, i, Reply: rsp!);
            }));

        foreach (var item in replies)
        {
            item.Reply.Header.SessionId.ShouldBe(item.SessionId);
            item.Reply.DecodeBody()!.GetString().ShouldBe($"ECHO-{item.SessionId}:REQ-{item.i}");
        }

        foreach (ushort sid in sessionIds)
        {
            passiveObserved[sid].Count.ShouldBe(4);
            passiveObserved[sid].ShouldAllBe(m => m.Header.SessionId == sid);
        }

        await activeHandles[1].DeselectAsync();
        activeHandles[1].IsSelected.ShouldBeFalse();
        passiveHandles[1].IsSelected.ShouldBeFalse();
        activeHandles[0].IsSelected.ShouldBeTrue();
        activeHandles[2].IsSelected.ShouldBeTrue();

        await Should.ThrowAsync<HsmsException>(() => activeHandles[1].SendPrimaryAsync(1, 1));

        var s1Reply = await activeHandles[0].SendPrimaryAsync(1, 1, SecsItem.A("AFTER-DESELECT"));
        var s3Reply = await activeHandles[2].SendPrimaryAsync(1, 1, SecsItem.A("AFTER-DESELECT"));
        s1Reply!.DecodeBody()!.GetString().ShouldBe("ECHO-1:AFTER-DESELECT");
        s3Reply!.DecodeBody()!.GetString().ShouldBe("ECHO-3:AFTER-DESELECT");
    }

    [Theory]
    [InlineData(10, false)]
    [InlineData(99, true)]
    public async Task UnselectedSession_InboundDataMessage_ReturnsRejectReason4(
        ushort targetSessionId,
        bool unknownSessionId)
    {
        await using var context = new FaultInjectionConnectionContext();
        await using var passive = new HsmsGsMultiplexer(context, new HsmsGsOptions { Role = HsmsGsRole.Passive });

        var passiveErrors = new ConcurrentQueue<HsmsProtocolErrorEventArgs>();
        var errorSeen = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        passive.ProtocolError += (_, e) =>
        {
            passiveErrors.Enqueue(e);
            if (e.Kind == HsmsProtocolErrorKind.UnexpectedDataWhileNotSelected)
            {
                errorSeen.TrySetResult(true);
            }
        };

        var session1 = passive.GetOrAddSession(1);
        int session1PrimaryCount = 0;
        session1.PrimaryMessageReceived += (_, _) => Interlocked.Increment(ref session1PrimaryCount);

        if (!unknownSessionId)
        {
            _ = passive.GetOrAddSession(targetSessionId);
        }

        await passive.StartAsync();

        // Select only SessionId 1
        await WriteFrameAsync(context, HsmsMessage.CreateSelectRequest(0x1001u, 1));
        var selRsp = await ReadFrameAsync(context.PeerInput);
        selRsp.Header.SType.ShouldBe(HsmsSType.SelectRsp);
        selRsp.Header.SelectStatus.ShouldBe((byte)0);

        // Send DataMessage for unselected targetSessionId -> must receive Reject.req(reason=4)
        await WriteFrameAsync(context, HsmsMessage.CreateData(targetSessionId, 1, 1, true, 0x2001u, SecsItem.A("UNSELECTED")));
        var reject = await ReadFrameAsync(context.PeerInput);
        reject.Header.SType.ShouldBe(HsmsSType.RejectReq);
        reject.Header.RejectReason.ShouldBe((byte)4);
        reject.Header.SessionId.ShouldBe(targetSessionId);
        reject.Header.SystemBytes.ShouldBe(0x2001u);

        await errorSeen.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Volatile.Read(ref session1PrimaryCount).ShouldBe(0);
        passiveErrors.Any(e =>
            e.Kind == HsmsProtocolErrorKind.UnexpectedDataWhileNotSelected
            && e.OffendingHeader?.SessionId == targetSessionId).ShouldBeTrue();
    }

    [Theory]
    [InlineData(1, false, 0)]
    [InlineData(1, true, 1)]
    [InlineData(77, false, 3)]
    public async Task SelectControl_SessionValidation_ValidatesAllowedSessionsAndAlreadySelectedStatus(
        ushort sessionId,
        bool preSelectFirst,
        byte expectedStatus)
    {
        await using var context = new FaultInjectionConnectionContext();
        await using var passive = new HsmsGsMultiplexer(context, new HsmsGsOptions
        {
            Role = HsmsGsRole.Passive,
            AllowedSessionIds = [1, 2, 3]
        });

        await passive.StartAsync();

        if (preSelectFirst)
        {
            await WriteFrameAsync(context, HsmsMessage.CreateSelectRequest(0x3001u, sessionId));
            var first = await ReadFrameAsync(context.PeerInput);
            first.Header.SelectStatus.ShouldBe((byte)0);
        }

        await WriteFrameAsync(context, HsmsMessage.CreateSelectRequest(0x3002u, sessionId));
        var rsp = await ReadFrameAsync(context.PeerInput);
        rsp.Header.SType.ShouldBe(HsmsSType.SelectRsp);
        rsp.Header.SelectStatus.ShouldBe(expectedStatus);
    }

    private static ValueTask WriteFrameAsync(FaultInjectionConnectionContext ctx, HsmsMessage msg)
    {
        var writer = new ArrayBufferWriter<byte>();
        new HsmsCodec().Encode(msg, writer);
        return ctx.WriteInboundAsync(writer.WrittenSpan.ToArray());
    }

    private static async Task<HsmsMessage> ReadFrameAsync(PipeReader reader)
    {
        var codec = new HsmsCodec();
        while (true)
        {
            var result = await reader.ReadAsync();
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
