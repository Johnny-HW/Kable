namespace Kable.Hsms.Tests;

using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Common.Testing.Traits;
using Kable.Core;
using Kable.Exceptions;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;
using Microsoft.Extensions.Time.Testing;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Integration)]
public sealed class HsmsServerTests
{
    [Fact]
    public async Task HsmsServer_PassiveRoundTrip_SelectPrimaryReplyLinktestSeparate()
    {
        await using var server = new HsmsServer(new HsmsOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            SessionId = 10,
            T7NotSelectedTimeout = TimeSpan.FromSeconds(10)
        });

        var received = new ConcurrentQueue<HsmsServerMessageEventArgs>();
        server.PrimaryMessageReceived += (_, args) =>
        {
            received.Enqueue(args);
            if (args.Message.Header.Stream == 1 && args.Message.Header.Function == 1)
                _ = server.ReplyAsync(args.Message, SecsItem.L(SecsItem.A("EQUIP"), SecsItem.A("2.0")));
        };

        await server.StartAsync();
        server.IsRunning.ShouldBeTrue();
        server.Port.ShouldBeGreaterThan(0);

        await using var client = new HsmsClient(new HsmsOptions
        {
            Host = "127.0.0.1",
            Port = server.Port,
            SessionId = 10,
            T3ReplyTimeout = TimeSpan.FromSeconds(5)
        });

        await client.ConnectAsync();
        client.IsSelected.ShouldBeTrue();
        await client.LinktestAsync();

        var s1f2 = await client.SendPrimaryAsync(1, 1);
        s1f2.ShouldNotBeNull();
        s1f2!.Header.Stream.ShouldBe((byte)1);
        s1f2.Header.Function.ShouldBe((byte)2);
        s1f2.DecodeBody()![0].GetString().ShouldBe("EQUIP");
        received.ShouldHaveSingleItem();

        await client.DisconnectAsync();
        await WaitUntilAsync(() => server.ActiveSessionCount == 0);
        server.ActiveSessionCount.ShouldBe(0);
    }

    [Fact]
    public async Task HsmsServer_EnforcesT7NotSelectedTimeout_WithFakeTimeProvider()
    {
        var clock = new FakeTimeProvider();
        await using var server = new HsmsServer(new HsmsOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            SessionId = 1,
            T7NotSelectedTimeout = TimeSpan.FromSeconds(10),
            TimeProvider = clock
        });

        var errors = new ConcurrentQueue<HsmsProtocolErrorEventArgs>();
        server.ProtocolError += (_, e) => errors.Enqueue(e);

        await server.StartAsync();

        using var rawTcp = new TcpClient();
        await rawTcp.ConnectAsync("127.0.0.1", server.Port);
        await WaitUntilAsync(() => server.ActiveSessionCount == 1);

        clock.Advance(TimeSpan.FromSeconds(10));
        await WaitUntilAsync(() => server.ActiveSessionCount == 0);

        server.ActiveSessionCount.ShouldBe(0);
        errors.ShouldContain(e => e.Kind == HsmsProtocolErrorKind.NotSelectedTimeoutT7);
    }

    [Fact]
    public async Task HsmsServer_DataMessageBeforeSelect_RepliesWithRejectReq()
    {
        await using var server = new HsmsServer(new HsmsOptions { Host = "127.0.0.1", Port = 0, SessionId = 7, AutoRejectUnexpected = true });
        await server.StartAsync();

        await using var client = new HsmsClient(new HsmsOptions { Host = "127.0.0.1", Port = server.Port, SessionId = 7, AutoSelect = false });

        await client.ConnectAsync();
        var ex = await Should.ThrowAsync<HsmsException>(() => client.SendPrimaryAsync(1, 1, SecsItem.A("UNSELECTED")));
        ex.SType.ShouldBe(HsmsSType.RejectReq);
        ex.RejectReason.ShouldBe((byte)4);
    }

    [Fact]
    public async Task HsmsServer_OutboundPrimary_S6F11RoundTrip_CorrelatesBySystemBytes()
    {
        var (server, client) = await StartSelectedPairAsync(sessionId: 10);
        await using var _s = server;
        await using var _c = client;

        var clientReceived = new ConcurrentQueue<HsmsMessage>();
        client.PrimaryMessageReceived += (_, msg) =>
        {
            clientReceived.Enqueue(msg);
            if (msg.Header.Stream == 6 && msg.Header.Function == 11)
                _ = client.ReplyAsync(msg, SecsItem.B(0x00));
            else if (msg.Header.Stream == 1 && msg.Header.Function == 13)
                _ = client.ReplyAsync(msg, SecsItem.L(SecsItem.B(0x00), SecsItem.L()));
        };

        var s6f12 = await server.SendPrimaryAsync(6, 11, SecsItem.L(SecsItem.U4(100), SecsItem.U4(200), SecsItem.L()));
        s6f12.ShouldNotBeNull();
        s6f12!.Header.Stream.ShouldBe((byte)6);
        s6f12.Header.Function.ShouldBe((byte)12);
        s6f12.DecodeBody()!.GetBytes()[0].ShouldBe((byte)0x00);

        var s1f14 = await server.SendPrimaryAsync(1, 13, SecsItem.L());
        s1f14.ShouldNotBeNull();
        s1f14!.Header.Function.ShouldBe((byte)14);

        var noReply = await server.SendPrimaryAsync(5, 1, SecsItem.L(SecsItem.B(0x80), SecsItem.U4(1), SecsItem.A("ALARM")), replyExpected: false);
        noReply.ShouldBeNull();
        await WaitUntilAsync(() => clientReceived.Any(m => m.Header.Stream == 5 && m.Header.Function == 1));
    }

    [Fact]
    public async Task HsmsServer_OutboundPrimary_T3Timeout_ThrowsDeviceTimeoutException()
    {
        var clock = new FakeTimeProvider();
        var (server, client) = await StartSelectedPairAsync(sessionId: 3, t3: TimeSpan.FromSeconds(5), clock: clock);
        await using var _s = server;
        await using var _c = client;

        var clientSawPrimary = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.PrimaryMessageReceived += (_, msg) =>
        {
            if (msg.Header.Stream == 6 && msg.Header.Function == 11) clientSawPrimary.TrySetResult(true);
        };

        var sendTask = server.SendPrimaryAsync(6, 11, SecsItem.U4(42));
        await clientSawPrimary.Task.WaitAsync(TimeSpan.FromSeconds(5));
        sendTask.IsCompleted.ShouldBeFalse();

        clock.Advance(TimeSpan.FromSeconds(5));
        await Should.ThrowAsync<DeviceTimeoutException>(() => sendTask);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HsmsServer_OutboundPrimary_DisconnectOrDeselect_FailsPendingImmediately(bool useDeselect)
    {
        if (!useDeselect)
        {
            var (server, client) = await StartSelectedPairAsync(sessionId: 4, t3: TimeSpan.FromSeconds(45));
            await using var _s = server;
            await using var _c = client;
            var sawPrimary = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            client.PrimaryMessageReceived += (_, _) => sawPrimary.TrySetResult(true);
            var pending = server.SendPrimaryAsync(10, 1, SecsItem.L(SecsItem.B(0), SecsItem.A("MSG")));
            await sawPrimary.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await client.DisconnectAsync();
            await Should.ThrowAsync<DeviceDisconnectedException>(() => pending.WaitAsync(TimeSpan.FromSeconds(5)));
            return;
        }

        await using var deselectServer = new HsmsServer(new HsmsOptions
        {
            Host = "127.0.0.1", Port = 0, SessionId = 4, T3ReplyTimeout = TimeSpan.FromSeconds(45)
        });
        await deselectServer.StartAsync();
        using var rawTcp = new TcpClient();
        await rawTcp.ConnectAsync("127.0.0.1", deselectServer.Port);
        var stream = rawTcp.GetStream();
        await SendAndReadControlAsync(stream, HsmsMessage.CreateSelectRequest(1, 4));
        await WaitUntilAsync(() => deselectServer.HasSelectedSession);
        var pendingOnDeselect = deselectServer.SendPrimaryAsync(6, 11, SecsItem.U4(9));
        await SendRawControlAsync(stream, HsmsMessage.CreateDeselectRequest(2, 4));
        await Should.ThrowAsync<DeviceDisconnectedException>(() => pendingOnDeselect.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Theory]
    [InlineData("Deselect")]
    [InlineData("Separate")]
    [InlineData("TcpAbort")]
    public async Task HsmsServer_SessionEvents_FireOnSelectAndDisconnectTransitions(string disconnectKind)
    {
        await using var server = new HsmsServer(new HsmsOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            SessionId = 9,
            T7NotSelectedTimeout = TimeSpan.FromSeconds(30)
        });

        var selected = new ConcurrentQueue<ServerSessionEventArgs<HsmsMessage>>();
        var disconnected = new ConcurrentQueue<ServerSessionEventArgs<HsmsMessage>>();
        server.SessionSelected += (_, e) => selected.Enqueue(e);
        server.SessionDisconnected += (_, e) => disconnected.Enqueue(e);
        await server.StartAsync();
        server.HasSelectedSession.ShouldBeFalse();

        using (var rawTcp = new TcpClient())
        {
            await rawTcp.ConnectAsync("127.0.0.1", server.Port);
            await WaitUntilAsync(() => server.ActiveSessionCount == 1);
            server.HasSelectedSession.ShouldBeFalse();

            var stream = rawTcp.GetStream();
            await SendAndReadControlAsync(stream, HsmsMessage.CreateSelectRequest(1, 9));
            await WaitUntilAsync(() => selected.Count == 1);
            server.HasSelectedSession.ShouldBeTrue();

            if (string.Equals(disconnectKind, "Deselect", StringComparison.Ordinal))
            {
                await SendAndReadControlAsync(stream, HsmsMessage.CreateDeselectRequest(2, 9));
                await WaitUntilAsync(() => disconnected.Count == 1);
                server.HasSelectedSession.ShouldBeFalse();
                server.ActiveSessionCount.ShouldBe(1);
            }
            else if (string.Equals(disconnectKind, "Separate", StringComparison.Ordinal))
            {
                await SendRawControlAsync(stream, HsmsMessage.CreateSeparateRequest(2, 9));
                await WaitUntilAsync(() => disconnected.Count == 1 && server.ActiveSessionCount == 0);
                server.HasSelectedSession.ShouldBeFalse();
            }
        }

        if (string.Equals(disconnectKind, "TcpAbort", StringComparison.Ordinal))
        {
            await WaitUntilAsync(() => disconnected.Count == 1 && server.ActiveSessionCount == 0);
            disconnected.ShouldHaveSingleItem();
            server.HasSelectedSession.ShouldBeFalse();
        }
    }

    [Fact]
    public async Task HsmsServer_SendS9ErrorAsync_ByOffendingPrimary_RoutesToOriginatingSession()
    {
        var (server, client) = await StartSelectedPairAsync(sessionId: 12);
        await using var _s = server;
        await using var _c = client;

        server.PrimaryMessageReceived += (_, args) =>
        {
            if (args.Message.Header.Stream == 1 && args.Message.Header.Function == 99)
                _ = server.SendS9ErrorAsync(args.Message, 5);
        };

        var s9Received = new TaskCompletionSource<HsmsMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.PrimaryMessageReceived += (_, msg) =>
        {
            if (msg.Header.Stream == 9 && msg.Header.Function == 5) s9Received.TrySetResult(msg);
        };

        await client.SendPrimaryAsync(1, 99, replyExpected: false);

        var s9 = await s9Received.Task.WaitAsync(TimeSpan.FromSeconds(5));
        s9.Header.Stream.ShouldBe((byte)9);
        s9.Header.Function.ShouldBe((byte)5);
        s9.DecodeBody()!.GetBytes().Length.ShouldBe(HsmsHeader.HeaderSize);
    }

    private static async Task<(HsmsServer Server, HsmsClient Client)> StartSelectedPairAsync(
        ushort sessionId, TimeSpan? t3 = null, FakeTimeProvider? clock = null)
    {
        var timeout = t3 ?? TimeSpan.FromSeconds(5);
        var server = new HsmsServer(new HsmsOptions
        {
            Host = "127.0.0.1", Port = 0, SessionId = sessionId, T3ReplyTimeout = timeout, TimeProvider = clock
        });
        await server.StartAsync();
        var client = new HsmsClient(new HsmsOptions
        {
            Host = "127.0.0.1", Port = server.Port, SessionId = sessionId, T3ReplyTimeout = timeout
        });
        await client.ConnectAsync();
        await WaitUntilAsync(() => server.HasSelectedSession);
        return (server, client);
    }

    private static async Task SendRawControlAsync(NetworkStream stream, HsmsMessage message)
    {
        byte[] frame = new byte[4 + HsmsHeader.HeaderSize];
        frame[3] = HsmsHeader.HeaderSize;
        message.Header.WriteTo(frame.AsSpan(4, HsmsHeader.HeaderSize));
        await stream.WriteAsync(frame);
        await stream.FlushAsync();
    }

    private static async Task<HsmsHeader> SendAndReadControlAsync(NetworkStream stream, HsmsMessage message)
    {
        await SendRawControlAsync(stream, message);
        byte[] frame = new byte[4 + HsmsHeader.HeaderSize];
        await stream.ReadExactlyAsync(frame);
        return HsmsHeader.ReadFrom(frame.AsSpan(4, HsmsHeader.HeaderSize));
    }

    private static async Task WaitUntilAsync(Func<bool> predicate)
    {
        for (int i = 0; i < 80 && !predicate(); i++) await Task.Delay(25);
    }
}
