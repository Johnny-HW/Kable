namespace Kable.Hsms.Tests;

using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Kable.Exceptions;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

public sealed class HsmsClientTests
{
    [Fact]
    public async Task ConnectAndDisconnect_PerformsSelectAndSeparate()
    {
        await using var server = new MockHsmsEndpoint();
        await using var client = new HsmsClient(new HsmsOptions
        {
            Host = "127.0.0.1",
            Port = server.Port,
            SessionId = 7
        });

        await client.ConnectAsync();
        Assert.True(client.IsConnected);
        Assert.True(client.IsSelected);
        Assert.Equal(1, server.SelectCount);

        await client.LinktestAsync();

        await client.DisconnectAsync();
        Assert.False(client.IsConnected);
        Assert.False(client.IsSelected);

        await WaitUntilAsync(() => server.SeparateCount >= 1);
        Assert.Equal(1, server.SeparateCount);
    }

    [Fact]
    public async Task Connect_NonZeroSelectStatus_ThrowsHsmsException()
    {
        await using var server = new MockHsmsEndpoint { SelectStatus = 2 };
        await using var client = new HsmsClient(new HsmsOptions
        {
            Host = "127.0.0.1",
            Port = server.Port
        });

        var ex = await Assert.ThrowsAsync<HsmsException>(() => client.ConnectAsync());
        Assert.Equal((byte)2, ex.SelectStatus);
        Assert.Equal(HsmsSType.SelectRsp, ex.SType);
    }

    [Fact]
    public async Task ConcurrentPrimaryRequests_OutOfOrderReplies_CorrelateBySystemBytes()
    {
        await using var server = new MockHsmsEndpoint();
        var req1Seen = new TaskCompletionSource<HsmsMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var req2Seen = new TaskCompletionSource<HsmsMessage>(TaskCreationOptions.RunContinuationsAsynchronously);

        server.OnDataMessage = (msg, _) =>
        {
            if (msg.Header.Function == 1) req1Seen.TrySetResult(msg);
            if (msg.Header.Function == 3) req2Seen.TrySetResult(msg);
            return Task.CompletedTask;
        };

        await using var client = new HsmsClient(new HsmsOptions
        {
            Host = "127.0.0.1",
            Port = server.Port,
            SessionId = 1,
            T3ReplyTimeout = TimeSpan.FromSeconds(5)
        });

        await client.ConnectAsync();

        var task1 = client.SendPrimaryAsync(1, 1, SecsItem.A("REQ-1"));
        var task2 = client.SendPrimaryAsync(1, 3, SecsItem.A("REQ-2"));

        var m1 = await req1Seen.Task;
        var m2 = await req2Seen.Task;

        // Reply to second request BEFORE first request
        await server.SendAsync(HsmsMessage.CreateData(1, 1, 4, false, m2.Header.SystemBytes, SecsItem.A("RSP-2")));
        await server.SendAsync(HsmsMessage.CreateData(1, 1, 2, false, m1.Header.SystemBytes, SecsItem.A("RSP-1")));

        var r1 = await task1;
        var r2 = await task2;

        Assert.NotNull(r1);
        Assert.NotNull(r2);
        Assert.Equal("RSP-1", r1!.DecodeBody()!.GetString());
        Assert.Equal("RSP-2", r2!.DecodeBody()!.GetString());
    }

    [Fact]
    public async Task UnsolicitedPrimaryMessages_DeliveredWhilePrimaryInFlight_AndCanReply()
    {
        await using var server = new MockHsmsEndpoint();
        var s1f1Arrived = new TaskCompletionSource<HsmsMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var s6f12Arrived = new TaskCompletionSource<HsmsMessage>(TaskCreationOptions.RunContinuationsAsynchronously);

        server.OnDataMessage = (msg, _) =>
        {
            if (msg.Header.Stream == 1 && msg.Header.Function == 1) s1f1Arrived.TrySetResult(msg);
            if (msg.Header.Stream == 6 && msg.Header.Function == 12) s6f12Arrived.TrySetResult(msg);
            return Task.CompletedTask;
        };

        await using var client = new HsmsClient(new HsmsOptions
        {
            Host = "127.0.0.1",
            Port = server.Port,
            SessionId = 1,
            T3ReplyTimeout = TimeSpan.FromSeconds(5)
        });

        var autonomousEvents = new ConcurrentQueue<HsmsMessage>();
        client.PrimaryMessageReceived += (_, msg) =>
        {
            autonomousEvents.Enqueue(msg);
            if (msg.Header.Stream == 6 && msg.Header.Function == 11)
            {
                _ = client.ReplyAsync(msg, SecsItem.B(0x00));
            }
        };

        await client.ConnectAsync();

        var s1f1Task = client.SendPrimaryAsync(1, 1);
        var req = await s1f1Arrived.Task;

        // Server pushes unsolicited S6F11 and S5F1 while S1F1 is waiting for S1F2
        await server.SendAsync(HsmsMessage.CreateData(1, 6, 11, true, 0x1000_0001, SecsItem.L(SecsItem.U4(42))));
        await server.SendAsync(HsmsMessage.CreateData(1, 5, 1, false, 0x1000_0002, SecsItem.L(SecsItem.U4(99))));

        await WaitUntilAsync(() => autonomousEvents.Count >= 2);
        var s6f12 = await s6f12Arrived.Task;
        Assert.Equal(0x1000_0001u, s6f12.Header.SystemBytes);
        Assert.Equal((byte)0x00, s6f12.DecodeBody()!.GetBytes()[0]);

        // Now complete S1F1
        await server.SendAsync(HsmsMessage.CreateData(1, 1, 2, false, req.Header.SystemBytes, SecsItem.L(SecsItem.A("MDLN"), SecsItem.A("1.0"))));
        var s1f2 = await s1f1Task;
        Assert.Equal("MDLN", s1f2!.DecodeBody()![0].GetString());
        Assert.Contains(autonomousEvents, m => m.Header.Stream == 5 && m.Header.Function == 1);
    }

    [Fact]
    public async Task IncomingLinktestReq_AutoRepliesWithMatchingSystemBytes()
    {
        await using var server = new MockHsmsEndpoint();
        await using var client = new HsmsClient(new HsmsOptions
        {
            Host = "127.0.0.1",
            Port = server.Port
        });

        await client.ConnectAsync();
        await server.SendAsync(HsmsMessage.CreateLinktestRequest(0xCAFE_BABE));

        await WaitUntilAsync(() => server.LinktestRspReceivedCount >= 1);
        var rsp = server.ReceivedMessages.LastOrDefault(m => m.Header.SType == HsmsSType.LinktestRsp);
        Assert.NotNull(rsp);
        Assert.Equal(0xCAFE_BABEu, rsp!.Header.SystemBytes);
    }

    [Fact]
    public async Task T3Timeout_ThrowsDeviceTimeoutException_AndDiRegistrationWorks()
    {
        await using var server = new MockHsmsEndpoint();
        var services = new ServiceCollection();
        services.AddKableHsms(o =>
        {
            o.Host = "127.0.0.1";
            o.Port = server.Port;
            o.SessionId = 3;
            o.T6ControlTimeout = TimeSpan.FromSeconds(3);
            o.T3ReplyTimeout = TimeSpan.FromMilliseconds(120);
        });

        await using var provider = services.BuildServiceProvider();
        var client = provider.GetRequiredService<IHsmsClient>();

        await client.ConnectAsync();
        server.ResponseDelay = TimeSpan.FromSeconds(2);

        await Assert.ThrowsAsync<DeviceTimeoutException>(() => client.SendPrimaryAsync(1, 1));
    }

    private static async Task WaitUntilAsync(Func<bool> predicate)
    {
        for (int i = 0; i < 60 && !predicate(); i++)
        {
            await Task.Delay(25);
        }
    }
}
