namespace Kable.Hsms.Tests;

using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net.Sockets;
using System.Threading.Tasks;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;
using Microsoft.Extensions.Time.Testing;
using Xunit;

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
            {
                _ = server.ReplyAsync(args.Message, SecsItem.L(SecsItem.A("EQUIP"), SecsItem.A("2.0")));
            }
        };

        await server.StartAsync();
        Assert.True(server.IsRunning);
        Assert.True(server.Port > 0);

        await using var client = new HsmsClient(new HsmsOptions
        {
            Host = "127.0.0.1",
            Port = server.Port,
            SessionId = 10,
            T3ReplyTimeout = TimeSpan.FromSeconds(5)
        });

        await client.ConnectAsync();
        Assert.True(client.IsSelected);
        await client.LinktestAsync();

        var s1f2 = await client.SendPrimaryAsync(1, 1);
        Assert.NotNull(s1f2);
        Assert.Equal((byte)1, s1f2!.Header.Stream);
        Assert.Equal((byte)2, s1f2.Header.Function);
        Assert.Equal("EQUIP", s1f2.DecodeBody()![0].GetString());
        Assert.Single(received);

        await client.DisconnectAsync();
        await WaitUntilAsync(() => server.ActiveSessionCount == 0);
        Assert.Equal(0, server.ActiveSessionCount);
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

        Assert.Equal(0, server.ActiveSessionCount);
        Assert.Contains(errors, e => e.Kind == HsmsProtocolErrorKind.NotSelectedTimeoutT7);
    }

    [Fact]
    public async Task HsmsServer_DataMessageBeforeSelect_RepliesWithRejectReq()
    {
        await using var server = new HsmsServer(new HsmsOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            SessionId = 7,
            AutoRejectUnexpected = true
        });

        await server.StartAsync();

        await using var client = new HsmsClient(new HsmsOptions
        {
            Host = "127.0.0.1",
            Port = server.Port,
            SessionId = 7,
            AutoSelect = false
        });

        await client.ConnectAsync();
        var ex = await Assert.ThrowsAsync<HsmsException>(() => client.SendPrimaryAsync(1, 1, SecsItem.A("UNSELECTED")));
        Assert.Equal(HsmsSType.RejectReq, ex.SType);
        Assert.Equal((byte)4, ex.RejectReason);
    }

    private static async Task WaitUntilAsync(Func<bool> predicate)
    {
        for (int i = 0; i < 80 && !predicate(); i++)
        {
            await Task.Delay(25);
        }
    }
}
