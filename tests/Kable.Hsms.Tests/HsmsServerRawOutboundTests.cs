namespace Kable.Hsms.Tests;

using System;
using System.Collections.Concurrent;
using System.Linq;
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
public sealed class HsmsServerRawOutboundTests
{
    [Fact]
    public async Task RawFrameOutboundHelpers_CodecAndServerReplay_PreservePayloadAndCorrelateSystemBytes()
    {
        var ct = TestContext.Current.CancellationToken;
        var original = HsmsMessage.CreateData(7, 6, 11, replyExpected: true, systemBytes: 123, SecsItem.A("SPOOL"));
        byte[] encoded = HsmsCodec.EncodeFrame(original);
        byte[] rewritten = HsmsCodec.WithSystemBytes(encoded, 999);
        var decoded = HsmsCodec.DecodeFrame(rewritten);
        decoded.Header.SystemBytes.ShouldBe(999u);
        decoded.DecodeBody()!.GetString().ShouldBe("SPOOL");

        await using var server = new HsmsServer(new HsmsOptions { Host = "127.0.0.1", Port = 0, SessionId = 7 });
        await server.StartAsync(ct);

        var clientSeen = new ConcurrentQueue<HsmsMessage>();
        await using var client = new HsmsClient(new HsmsOptions { Host = "127.0.0.1", Port = server.Port, SessionId = 7 });
        client.PrimaryMessageReceived += (_, msg) =>
        {
            clientSeen.Enqueue(msg);
            if (msg.Header.WBit) _ = client.ReplyAsync(msg, SecsItem.B(0x00));
        };
        await client.ConnectAsync(ct);
        await WaitUntilAsync(() => server.HasSelectedSession, ct);

        uint keptSys = await server.SendRawFrameAsync(
            HsmsCodec.EncodeFrame(HsmsMessage.CreateData(7, 5, 1, replyExpected: false, systemBytes: 555, SecsItem.A("ALM"))),
            assignFreshSystemBytes: false,
            ct: ct);
        keptSys.ShouldBe(555u);
        await WaitUntilAsync(() => clientSeen.Any(m => m.Header.SystemBytes == 555u), ct);

        var reply = await server.SendAndAwaitReplyAsync(encoded, assignFreshSystemBytes: true, ct: ct);
        reply.ShouldNotBeNull();
        reply!.Header.Stream.ShouldBe((byte)6);
        reply.Header.Function.ShouldBe((byte)12);
        reply.Header.SystemBytes.ShouldNotBe(123u);
        reply.DecodeBody()!.GetBytes()[0].ShouldBe((byte)0x00);

        var noWait = await server.SendAndAwaitReplyAsync(
            HsmsCodec.EncodeFrame(HsmsMessage.CreateData(7, 6, 11, replyExpected: false, systemBytes: 888)),
            assignFreshSystemBytes: true,
            ct: ct);
        noWait.ShouldBeNull();
    }

    [Fact]
    public async Task SendAndAwaitReplyAsync_T3Timeout_ThrowsDeviceTimeoutException()
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new FakeTimeProvider();
        await using var server = new HsmsServer(new HsmsOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            SessionId = 7,
            T3ReplyTimeout = TimeSpan.FromSeconds(3),
            TimeProvider = clock
        });
        await server.StartAsync(ct);

        var sawPrimary = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var client = new HsmsClient(new HsmsOptions { Host = "127.0.0.1", Port = server.Port, SessionId = 7 });
        client.PrimaryMessageReceived += (_, _) => sawPrimary.TrySetResult(true);
        await client.ConnectAsync(ct);
        await WaitUntilAsync(() => server.HasSelectedSession, ct);

        byte[] frame = HsmsCodec.EncodeFrame(HsmsMessage.CreateData(7, 6, 11, replyExpected: true, systemBytes: 1, SecsItem.U4(99)));
        var pending = server.SendAndAwaitReplyAsync(frame, ct: ct);
        await sawPrimary.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);

        clock.Advance(TimeSpan.FromSeconds(3));
        await Should.ThrowAsync<DeviceTimeoutException>(() => pending);
    }

    [Fact]
    public async Task HsmsCodec_DecodeFrameAndServerUpdateTimers_ValidateBounds()
    {
        byte[] truncated = new byte[12];
        Should.Throw<ProtocolViolationException>(() => HsmsCodec.DecodeFrame(truncated));

        byte[] badLen = new byte[14];
        badLen[3] = 5;
        Should.Throw<ProtocolViolationException>(() => HsmsCodec.DecodeFrame(badLen));

        await using var server = new HsmsServer(new HsmsOptions { Host = "127.0.0.1", Port = 0 });
        Should.Throw<ArgumentOutOfRangeException>(() => server.UpdateTimers(t3ReplyTimeout: TimeSpan.FromSeconds(-1)));
        Should.Throw<ArgumentOutOfRangeException>(() => server.UpdateTimers(linktestInterval: TimeSpan.FromSeconds(-1)));
    }

    private static async Task WaitUntilAsync(Func<bool> predicate, CancellationToken ct)
    {
        for (int i = 0; i < 80 && !predicate(); i++) await Task.Delay(25, ct);
    }
}
