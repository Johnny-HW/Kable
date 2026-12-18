namespace Kable.Hsms.Tests;

using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Common.Testing.Traits;
using Kable.Exceptions;
using Kable.Hsms.Codecs;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;
using Microsoft.Extensions.Time.Testing;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Integration)]
public sealed class HsmsServerHardeningTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IdleT8_PartialFrameStalls_AbortsConnectionAndRaisesIntercharacterTimeoutT8(bool selectFirst)
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new FakeTimeProvider();
        await using var server = CreateLoopbackServer(sessionId: 5, clock: clock, t7: TimeSpan.FromSeconds(30), t8: TimeSpan.FromSeconds(5));

        var errors = new ConcurrentQueue<HsmsProtocolErrorEventArgs>();
        server.ProtocolError += (_, e) => errors.Enqueue(e);
        await server.StartAsync(ct);

        using var rawTcp = new TcpClient();
        await rawTcp.ConnectAsync("127.0.0.1", server.Port, ct);
        var stream = rawTcp.GetStream();

        if (selectFirst)
        {
            var rsp = await SendAndReadControlAsync(stream, HsmsMessage.CreateSelectRequest(1, 5), ct);
            rsp.SelectStatus.ShouldBe((byte)0);
            await WaitUntilAsync(() => server.HasSelectedSession, ct);
        }
        else
        {
            await WaitUntilAsync(() => server.ActiveSessionCount == 1, ct);
        }

        byte[] partial = HsmsCodec.EncodeFrame(HsmsMessage.CreateData(5, 1, 1, true, 99, SecsItem.A("T8")));
        await stream.WriteAsync(partial.AsMemory(0, 6), ct);
        await stream.FlushAsync(ct);

        await Task.Delay(60, ct);
        server.ActiveSessionCount.ShouldBe(1);

        clock.Advance(TimeSpan.FromSeconds(5));
        await WaitUntilAsync(
            () => server.ActiveSessionCount == 0 && errors.Any(e => e.Kind == HsmsProtocolErrorKind.IntercharacterTimeoutT8),
            ct);

        server.ActiveSessionCount.ShouldBe(0);
        server.HasSelectedSession.ShouldBeFalse();
        errors.ShouldContain(e => e.Kind == HsmsProtocolErrorKind.IntercharacterTimeoutT8);
    }

    [Fact]
    public async Task IdleT8_PartialFrameCompletedBeforeTimeout_CancelsT8AndDispatchesMessage()
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new FakeTimeProvider();
        await using var server = CreateLoopbackServer(sessionId: 5, clock: clock, t7: TimeSpan.FromSeconds(30), t8: TimeSpan.FromSeconds(5));

        var errors = new ConcurrentQueue<HsmsProtocolErrorEventArgs>();
        var received = new ConcurrentQueue<HsmsMessage>();
        server.ProtocolError += (_, e) => errors.Enqueue(e);
        server.PrimaryMessageReceived += (_, e) => received.Enqueue(e.Message);
        await server.StartAsync(ct);

        using var rawTcp = new TcpClient();
        await rawTcp.ConnectAsync("127.0.0.1", server.Port, ct);
        var stream = rawTcp.GetStream();
        await SendAndReadControlAsync(stream, HsmsMessage.CreateSelectRequest(1, 5), ct);

        byte[] full = HsmsCodec.EncodeFrame(HsmsMessage.CreateData(5, 1, 1, false, 77, SecsItem.A("OK")));
        await stream.WriteAsync(full.AsMemory(0, 6), ct);
        await stream.FlushAsync(ct);

        await Task.Delay(50, ct);
        clock.Advance(TimeSpan.FromSeconds(3));

        await stream.WriteAsync(full.AsMemory(6), ct);
        await stream.FlushAsync(ct);

        await WaitUntilAsync(() => !received.IsEmpty, ct);
        received.ShouldHaveSingleItem();

        clock.Advance(TimeSpan.FromSeconds(10));
        await Task.Delay(50, ct);
        server.HasSelectedSession.ShouldBeTrue();
        errors.ShouldBeEmpty();
    }

    [Fact]
    public async Task SingleSelectedSession_SecondClientSelectRejected_SeparateDoesNotDisruptPrimary()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = CreateLoopbackServer(sessionId: 10, t3: TimeSpan.FromSeconds(5), singleSelected: true);

        int disconnectedCount = 0;
        server.PrimaryMessageReceived += (_, args) =>
        {
            if (args.Message.Header.Stream == 1 && args.Message.Header.Function == 1)
                _ = server.ReplyAsync(args.Message, SecsItem.L(SecsItem.A("OK")));
        };
        server.SessionDisconnected += (_, _) => Interlocked.Increment(ref disconnectedCount);
        await server.StartAsync(ct);

        await using var primaryClient = new HsmsClient(new HsmsOptions
        {
            Host = "127.0.0.1",
            Port = server.Port,
            SessionId = 10,
            T3ReplyTimeout = TimeSpan.FromSeconds(5)
        });
        await primaryClient.ConnectAsync(ct);
        primaryClient.IsSelected.ShouldBeTrue();

        using (var secondTcp = new TcpClient())
        {
            await secondTcp.ConnectAsync("127.0.0.1", server.Port, ct);
            var stream2 = secondTcp.GetStream();

            var selectRsp = await SendAndReadControlAsync(stream2, HsmsMessage.CreateSelectRequest(100, 10), ct);
            selectRsp.SType.ShouldBe(HsmsSType.SelectRsp);
            selectRsp.SelectStatus.ShouldBe((byte)1);

            await SendFrameAsync(stream2, HsmsMessage.CreateData(10, 1, 1, true, 101), ct);
            var rejectRsp = await ReadHeaderAsync(stream2, ct);
            rejectRsp.SType.ShouldBe(HsmsSType.RejectReq);
            rejectRsp.RejectReason.ShouldBe((byte)4);

            await SendFrameAsync(stream2, HsmsMessage.CreateSeparateRequest(102, 10), ct);
            await WaitUntilAsync(() => server.ActiveSessionCount == 1, ct);
        }

        disconnectedCount.ShouldBe(0);
        server.HasSelectedSession.ShouldBeTrue();
        var s1f2 = await primaryClient.SendPrimaryAsync(1, 1, ct: ct);
        s1f2.ShouldNotBeNull();
        s1f2!.Header.Function.ShouldBe((byte)2);

        await primaryClient.DisconnectAsync(ct);
        await WaitUntilAsync(() => !server.HasSelectedSession, ct);

        await using var replacementClient = new HsmsClient(new HsmsOptions
        {
            Host = "127.0.0.1",
            Port = server.Port,
            SessionId = 10
        });
        await replacementClient.ConnectAsync(ct);
        replacementClient.IsSelected.ShouldBeTrue();
    }

    [Fact]
    public async Task ActiveLinktest_PeriodicProbeUsesControlSessionId_AbortsOnT6Timeout()
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new FakeTimeProvider();
        await using var server = CreateLoopbackServer(
            sessionId: 42,
            clock: clock,
            t6: TimeSpan.FromSeconds(3),
            linktest: TimeSpan.FromSeconds(10));

        var errors = new ConcurrentQueue<HsmsProtocolErrorEventArgs>();
        server.ProtocolError += (_, e) => errors.Enqueue(e);
        await server.StartAsync(ct);

        using var rawTcp = new TcpClient();
        await rawTcp.ConnectAsync("127.0.0.1", server.Port, ct);
        var stream = rawTcp.GetStream();
        await SendAndReadControlAsync(stream, HsmsMessage.CreateSelectRequest(1, 42), ct);
        await WaitUntilAsync(() => server.HasSelectedSession, ct);

        clock.Advance(TimeSpan.FromSeconds(10));
        var probe1 = await ReadHeaderAsync(stream, ct);
        probe1.SType.ShouldBe(HsmsSType.LinktestReq);
        probe1.SessionId.ShouldBe(HsmsHeader.ControlSessionId);

        await SendFrameAsync(stream, HsmsMessage.CreateLinktestResponse(probe1.SystemBytes, probe1.SessionId), ct);
        await Task.Delay(40, ct);
        clock.Advance(TimeSpan.FromSeconds(4));
        server.HasSelectedSession.ShouldBeTrue();
        errors.ShouldBeEmpty();

        clock.Advance(TimeSpan.FromSeconds(6));
        var probe2 = await ReadHeaderAsync(stream, ct);
        probe2.SType.ShouldBe(HsmsSType.LinktestReq);

        clock.Advance(TimeSpan.FromSeconds(3));
        await WaitUntilAsync(() => !server.HasSelectedSession && server.ActiveSessionCount == 0, ct);
        errors.ShouldContain(e => e.Kind == HsmsProtocolErrorKind.LinktestTimeout);
    }

    [Fact]
    public async Task UpdateTimers_LiveT3AndLinktestInterval_RestartsAndStopsLinktest()
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new FakeTimeProvider();
        await using var server = CreateLoopbackServer(
            sessionId: 8,
            clock: clock,
            t3: TimeSpan.FromSeconds(30),
            t6: TimeSpan.FromSeconds(4),
            linktest: TimeSpan.Zero);
        await server.StartAsync(ct);

        using var rawTcp = new TcpClient();
        await rawTcp.ConnectAsync("127.0.0.1", server.Port, ct);
        var stream = rawTcp.GetStream();
        await SendAndReadControlAsync(stream, HsmsMessage.CreateSelectRequest(1, 8), ct);
        await WaitUntilAsync(() => server.HasSelectedSession, ct);

        clock.Advance(TimeSpan.FromSeconds(60));
        await Task.Delay(40, ct);
        stream.DataAvailable.ShouldBeFalse();

        server.UpdateTimers(t3ReplyTimeout: TimeSpan.FromSeconds(2), linktestInterval: TimeSpan.FromSeconds(5));

        var pendingT3 = server.SendPrimaryAsync(6, 11, SecsItem.U4(1), ct: ct);
        var s6f11 = await ReadHeaderAsync(stream, ct);
        s6f11.Stream.ShouldBe((byte)6);
        clock.Advance(TimeSpan.FromSeconds(2));
        await Should.ThrowAsync<DeviceTimeoutException>(() => pendingT3);

        clock.Advance(TimeSpan.FromSeconds(3));
        var lt = await ReadHeaderAsync(stream, ct);
        lt.SType.ShouldBe(HsmsSType.LinktestReq);
        await SendFrameAsync(stream, HsmsMessage.CreateLinktestResponse(lt.SystemBytes, lt.SessionId), ct);
        await Task.Delay(40, ct);

        server.UpdateTimers(linktestInterval: TimeSpan.Zero);
        clock.Advance(TimeSpan.FromSeconds(20));
        await Task.Delay(40, ct);
        stream.DataAvailable.ShouldBeFalse();
        server.HasSelectedSession.ShouldBeTrue();
    }

    private static HsmsServer CreateLoopbackServer(
        ushort sessionId, FakeTimeProvider? clock = null, TimeSpan? t3 = null, TimeSpan? t6 = null,
        TimeSpan? t7 = null, TimeSpan? t8 = null, TimeSpan? linktest = null, bool singleSelected = false) =>
        new(new HsmsOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            SessionId = sessionId,
            SingleSelectedSession = singleSelected,
            T3ReplyTimeout = t3 ?? TimeSpan.FromSeconds(45),
            T6ControlTimeout = t6 ?? TimeSpan.FromSeconds(5),
            T7NotSelectedTimeout = t7 ?? TimeSpan.FromSeconds(10),
            T8NetworkIntercharacterTimeout = t8 ?? TimeSpan.FromSeconds(5),
            LinktestInterval = linktest ?? TimeSpan.Zero,
            TimeProvider = clock
        });

    private static async Task SendFrameAsync(NetworkStream stream, HsmsMessage message, CancellationToken ct)
    {
        byte[] frame = HsmsCodec.EncodeFrame(message);
        await stream.WriteAsync(frame, ct);
        await stream.FlushAsync(ct);
    }

    private static async Task<HsmsHeader> ReadHeaderAsync(NetworkStream stream, CancellationToken ct)
    {
        byte[] lenPrefix = new byte[4];
        await stream.ReadExactlyAsync(lenPrefix, ct).AsTask().WaitAsync(TimeSpan.FromSeconds(5), ct);
        int bodyAndHeaderLen = (int)BinaryPrimitives.ReadUInt32BigEndian(lenPrefix);
        byte[] payload = new byte[bodyAndHeaderLen];
        await stream.ReadExactlyAsync(payload, ct).AsTask().WaitAsync(TimeSpan.FromSeconds(5), ct);
        return HsmsHeader.ReadFrom(payload.AsSpan(0, HsmsHeader.HeaderSize));
    }

    private static async Task<HsmsHeader> SendAndReadControlAsync(NetworkStream stream, HsmsMessage message, CancellationToken ct)
    {
        await SendFrameAsync(stream, message, ct);
        return await ReadHeaderAsync(stream, ct);
    }

    private static async Task WaitUntilAsync(Func<bool> predicate, CancellationToken ct)
    {
        for (int i = 0; i < 80 && !predicate(); i++) await Task.Delay(25, ct);
    }
}
