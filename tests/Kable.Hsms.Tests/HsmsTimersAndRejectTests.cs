namespace Kable.Hsms.Tests;

using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;
using Microsoft.Extensions.Time.Testing;
using Xunit;

public sealed class HsmsTimersAndRejectTests
{
    [Fact]
    public async Task T5ConnectSeparation_EnforcesMinimumDelayBetweenReconnects()
    {
        var clock = new FakeTimeProvider();
        await using var server = new MockHsmsEndpoint();
        await using var client = new HsmsClient(new HsmsOptions
        {
            Host = "127.0.0.1",
            Port = server.Port,
            SessionId = 1,
            T5ConnectSeparation = TimeSpan.FromSeconds(10),
            TimeProvider = clock
        });

        await client.ConnectAsync();
        await client.DisconnectAsync();

        var reconnectTask = client.ConnectAsync();
        await Task.Delay(50);
        Assert.False(reconnectTask.IsCompleted);

        clock.Advance(TimeSpan.FromSeconds(9));
        await Task.Delay(50);
        Assert.False(reconnectTask.IsCompleted);

        clock.Advance(TimeSpan.FromSeconds(1));
        await reconnectTask;
        Assert.True(client.IsConnected);
        Assert.True(client.IsSelected);
    }

    [Fact]
    public async Task T7NotSelectedTimeout_WhenAutoSelectFalseAndUnselected_DisconnectsAfterT7()
    {
        var clock = new FakeTimeProvider();
        await using var server = new MockHsmsEndpoint();
        var errors = new ConcurrentQueue<HsmsProtocolErrorEventArgs>();

        await using var client = new HsmsClient(new HsmsOptions
        {
            Host = "127.0.0.1",
            Port = server.Port,
            SessionId = 1,
            AutoSelect = false,
            T7NotSelectedTimeout = TimeSpan.FromSeconds(10),
            TimeProvider = clock
        });
        client.ProtocolError += (_, e) => errors.Enqueue(e);

        await client.ConnectAsync();
        Assert.True(client.IsConnected);
        Assert.False(client.IsSelected);

        clock.Advance(TimeSpan.FromSeconds(9));
        await Task.Delay(50);
        Assert.True(client.IsConnected);

        clock.Advance(TimeSpan.FromSeconds(1));
        await WaitUntilAsync(() => !client.IsConnected);
        Assert.False(client.IsConnected);
        Assert.Contains(errors, e => e.Kind == HsmsProtocolErrorKind.NotSelectedTimeoutT7);
    }

    [Fact]
    public async Task T7NotSelectedTimeout_WhenAutoSelectTrueStallsOnSelect_FailsAndDisconnects()
    {
        var clock = new FakeTimeProvider();
        await using var server = new MockHsmsEndpoint { SuppressSelectResponse = true };

        await using var client = new HsmsClient(new HsmsOptions
        {
            Host = "127.0.0.1",
            Port = server.Port,
            SessionId = 1,
            T6ControlTimeout = TimeSpan.FromSeconds(30),
            T7NotSelectedTimeout = TimeSpan.FromSeconds(10),
            TimeProvider = clock
        });

        var connectTask = client.ConnectAsync();
        await WaitUntilAsync(() => server.SelectCount >= 1);

        clock.Advance(TimeSpan.FromSeconds(10));
        await Assert.ThrowsAsync<HsmsException>(() => connectTask);
        Assert.False(client.IsConnected);
    }

    [Fact]
    public async Task ActiveLinktestLoop_SendsPeriodicLinktestAndDisconnectsOnT6Timeout()
    {
        var clock = new FakeTimeProvider();
        await using var server = new MockHsmsEndpoint();
        var errors = new ConcurrentQueue<HsmsProtocolErrorEventArgs>();

        await using var client = new HsmsClient(new HsmsOptions
        {
            Host = "127.0.0.1",
            Port = server.Port,
            SessionId = 1,
            LinktestInterval = TimeSpan.FromSeconds(30),
            T6ControlTimeout = TimeSpan.FromSeconds(5),
            TimeProvider = clock
        });
        client.ProtocolError += (_, e) => errors.Enqueue(e);

        await client.ConnectAsync();
        clock.Advance(TimeSpan.FromSeconds(30));
        await WaitUntilAsync(() => server.ReceivedMessages.Any(m => m.Header.SType == HsmsSType.LinktestReq));
        await Task.Delay(50);
        Assert.True(client.IsConnected);

        server.SuppressLinktestResponse = true;
        clock.Advance(TimeSpan.FromSeconds(30));
        await WaitUntilAsync(() => server.ReceivedMessages.Count(m => m.Header.SType == HsmsSType.LinktestReq) >= 2);

        clock.Advance(TimeSpan.FromSeconds(5));
        await WaitUntilAsync(() => !client.IsConnected);
        Assert.False(client.IsConnected);
        Assert.Contains(errors, e => e.Kind == HsmsProtocolErrorKind.LinktestTimeout);
    }

    [Fact]
    public async Task DefensiveProtocol_RejectsUnexpectedDataOrBadSTypePType_AndSendsS9Error()
    {
        await using var server = new MockHsmsEndpoint();
        var errors = new ConcurrentQueue<HsmsProtocolErrorEventArgs>();

        await using var client = new HsmsClient(new HsmsOptions
        {
            Host = "127.0.0.1",
            Port = server.Port,
            SessionId = 5,
            AutoSelect = false,
            AutoRejectUnexpected = true,
            T7NotSelectedTimeout = TimeSpan.FromSeconds(30)
        });
        client.OnProtocolError = e => errors.Enqueue(e);

        await client.ConnectAsync();

        // DataMessage while not selected -> Reject.req reason 4
        await server.SendAsync(HsmsMessage.CreateData(5, 1, 1, true, 0x0000_00A1, SecsItem.A("HI")));
        await WaitUntilAsync(() => server.ReceivedMessages.Any(m => m.Header.SType == HsmsSType.RejectReq));

        // Unknown SType (10) -> Reject.req reason 1
        await server.SendAsync(new HsmsMessage(HsmsHeader.CreateControl((HsmsSType)10, 0x0000_00A2)));
        // Unsupported PType (2) -> Reject.req reason 2
        await server.SendAsync(new HsmsMessage(new HsmsHeader(5, 0, 0, PType: 2, HsmsSType.DataMessage, 0x0000_00A3)));

        await WaitUntilAsync(() => server.ReceivedMessages.Count(m => m.Header.SType == HsmsSType.RejectReq) >= 3);

        var rejects = server.ReceivedMessages.Where(m => m.Header.SType == HsmsSType.RejectReq).ToList();
        Assert.Contains(rejects, r => r.Header.SystemBytes == 0xA1u && r.Header.RejectReason == 4);
        Assert.Contains(rejects, r => r.Header.SystemBytes == 0xA2u && r.Header.RejectReason == 1);
        Assert.Contains(rejects, r => r.Header.SystemBytes == 0xA3u && r.Header.RejectReason == 2);

        // Select via incoming SelectReq and verify S9F3 helper
        await server.SendAsync(HsmsMessage.CreateSelectRequest(0x0000_00A4, 5));
        await WaitUntilAsync(() => client.IsSelected);

        var badHeader = HsmsHeader.CreateData(5, 99, 1, true, 0x1234_5678);
        await client.SendS9ErrorAsync(3, badHeader);
        await WaitUntilAsync(() => server.ReceivedMessages.Any(m =>
            m.Header.SType == HsmsSType.DataMessage && m.Header.Stream == 9 && m.Header.Function == 3));

        var s9 = server.ReceivedMessages.Last(m => m.Header.Stream == 9 && m.Header.Function == 3);
        Assert.Equal(HsmsHeader.HeaderSize, s9.DecodeBody()!.GetBytes().Length);
        Assert.Contains(errors, e => e.Kind == HsmsProtocolErrorKind.UnexpectedDataWhileNotSelected);
        Assert.Contains(errors, e => e.Kind == HsmsProtocolErrorKind.UnknownSType);
        Assert.Contains(errors, e => e.Kind == HsmsProtocolErrorKind.UnsupportedPType);
    }

    private static async Task WaitUntilAsync(Func<bool> predicate)
    {
        for (int i = 0; i < 80 && !predicate(); i++)
        {
            await Task.Delay(25);
        }
    }
}
