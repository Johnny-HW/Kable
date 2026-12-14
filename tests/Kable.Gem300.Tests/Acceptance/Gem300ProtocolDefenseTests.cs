namespace Kable.Gem300.Tests.Acceptance;

using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Common.Testing.Traits;
using Shouldly;
using Kable.Engine;
using Kable.Exceptions;
using Kable.Gem;
using Kable.Gem.Host;
using Kable.Gem.Modeling;
using Kable.Gem.Transports;
using Kable.Gem300.Host;
using Kable.Hsms;
using Kable.Hsms.Codecs;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;
using Kable.Testing.Faults;
using Microsoft.Extensions.Time.Testing;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Integration)]
public sealed class Gem300ProtocolDefenseTests
{
    [Theory]
    [InlineData("T7")]
    [InlineData("T8")]
    public async Task TimeoutRecovery_T7AndT8_AbortsStalledSessionAndRecoversOnReconnect(string timeoutKind)
    {
        var clock = new FakeTimeProvider();
        GemModelDocument doc = await Gem300AcceptancePair.LoadFabModelAsync();
        await using var listener = new FaultServerListener();

        var serverHsms = new HsmsOptions
        {
            SessionId = 10,
            T3ReplyTimeout = TimeSpan.FromSeconds(5),
            T7NotSelectedTimeout = TimeSpan.FromSeconds(5),
            T8NetworkIntercharacterTimeout = TimeSpan.FromSeconds(5),
            TimeProvider = clock
        };

        await using var server = new HsmsServer(listener, serverHsms);
        await using var transport = new HsmsServerGemTransport(server, deviceId: 10, ownsServer: false);
        await using var gem = new GemEngine(transport, doc.ToGemOptions(), ownsTransport: false);
        await using var eq = new Gem300Engine(gem);
        _ = eq.ApplyModel(doc);
        await eq.StartAsync();

        if (timeoutKind == "T7")
        {
            var protocolErrors = new ConcurrentQueue<HsmsProtocolErrorEventArgs>();
            server.ProtocolError += (_, e) => protocolErrors.Enqueue(e);

            await using var ctx1 = new FaultInjectionConnectionContext();
            listener.EnqueuePeer(ctx1);
            var unselectedSession = new KableSession<HsmsMessage>(
                new FaultInjectionConnectionFactory(ctx1),
                new HsmsCodec(t8NetworkIntercharacterTimeout: TimeSpan.FromSeconds(5), timeProvider: clock));
            await using var unselectedClient = new HsmsClient(unselectedSession, new HsmsOptions
            {
                SessionId = 10,
                AutoSelect = false,
                T7NotSelectedTimeout = TimeSpan.FromSeconds(30),
                TimeProvider = clock
            });

            await unselectedClient.ConnectAsync();
            unselectedClient.IsConnected.ShouldBeTrue();
            await Gem300AcceptancePair.WaitUntilAsync(() => server.ActiveSessionCount == 1);
            await Gem300AcceptancePair.WaitUntilAsync(() =>
            {
                clock.Advance(TimeSpan.FromSeconds(1));
                return !unselectedClient.IsConnected && server.ActiveSessionCount == 0;
            });
            protocolErrors.ShouldContain(e => e.Kind == HsmsProtocolErrorKind.NotSelectedTimeoutT7);
        }
        else
        {
            await using var ctx1 = new FaultInjectionConnectionContext();
            var t8Session = new KableSession<HsmsMessage>(
                new FaultInjectionConnectionFactory(ctx1),
                new HsmsCodec(t8NetworkIntercharacterTimeout: TimeSpan.FromSeconds(5), timeProvider: clock));
            await using var t8Client = new HsmsClient(t8Session, new HsmsOptions
            {
                SessionId = 10,
                T3ReplyTimeout = TimeSpan.FromSeconds(5),
                T8NetworkIntercharacterTimeout = TimeSpan.FromSeconds(5),
                TimeProvider = clock
            });

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var peerTask = Task.Run(async () =>
            {
                uint selSysBytes = await ReadSystemBytesAsync(ctx1, cts.Token);
                byte[] selRsp = EncodeHsmsFrame(HsmsMessage.CreateSelectResponse(selSysBytes, 0, 10));
                await ctx1.WriteInboundAsync(selRsp, cts.Token);

                uint reqSysBytes = await ReadSystemBytesAsync(ctx1, cts.Token);
                byte[] partialRsp = EncodeHsmsFrame(HsmsMessage.CreateData(10, 14, 6, false, reqSysBytes, SecsItem.L()));
                await ctx1.WriteInboundAsync(partialRsp.AsMemory(0, 8), cts.Token);
                await Task.Delay(30, cts.Token);
                clock.Advance(TimeSpan.FromSeconds(6));
                await ctx1.WriteInboundAsync(partialRsp.AsMemory(8), cts.Token);
            }, cts.Token);

            await t8Client.ConnectAsync(cts.Token);
            await Should.ThrowAsync<KableException>(() => t8Client.SendPrimaryAsync(14, 5, SecsItem.L(), ct: cts.Token));
            await peerTask;
        }

        await using var cleanCtx = new FaultInjectionConnectionContext();
        listener.EnqueuePeer(cleanCtx);
        var cleanSession = new KableSession<HsmsMessage>(
            new FaultInjectionConnectionFactory(cleanCtx),
            new HsmsCodec(t8NetworkIntercharacterTimeout: TimeSpan.FromSeconds(5), timeProvider: clock));
        await using var host = new Gem300HostSimulator(new HsmsClient(cleanSession, serverHsms), ownsClient: true);

        await Gem300AcceptancePair.ConnectAndWaitAsync(eq.Gem, host.Gem);
        var types = await host.E39.GetObjectTypesAsync();
        types.Status.Succeeded.ShouldBeTrue();
    }

    [Theory]
    [InlineData(true, (ushort)99, (byte)1, (byte)1, false, (byte)1)]
    [InlineData(false, (ushort)10, (byte)99, (byte)1, false, (byte)3)]
    [InlineData(false, (ushort)10, (byte)14, (byte)99, false, (byte)5)]
    [InlineData(false, (ushort)10, (byte)16, (byte)99, false, (byte)5)]
    [InlineData(false, (ushort)10, (byte)3, (byte)17, true, (byte)7)]
    [InlineData(false, (ushort)10, (byte)14, (byte)1, true, (byte)7)]
    [InlineData(false, (ushort)10, (byte)16, (byte)11, true, (byte)7)]
    public async Task S9FxDefense_MalformedStreamFunctionOrPayload_ReturnsExpectedS9Error(
        bool strictDeviceId,
        ushort sessionId,
        byte stream,
        byte function,
        bool sendInvalidBody,
        byte expectedS9Function)
    {
        await using var pair = await Gem300AcceptancePair.CreateAsync();
        pair.Equipment.Gem.Router.ValidateDeviceId = strictDeviceId;

        var s9Tcs = new TaskCompletionSource<GemHostS9Error>(TaskCreationOptions.RunContinuationsAsynchronously);
        SecsItem body = sendInvalidBody ? SecsItem.A("MALFORMED") : SecsItem.L();

        GemHostS9Error received;
        if (sessionId == pair.Equipment.Gem.Options.DeviceId)
        {
            pair.Host.Gem.S9ErrorReceived += (_, err) => s9Tcs.TrySetResult(err);
            await pair.Host.SendRawAsync(stream, function, body, replyExpected: false);
            received = await s9Tcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        else
        {
            await using var rogueHost = new Gem300HostSimulator(new HsmsOptions
            {
                Host = "127.0.0.1",
                Port = pair.Transport.Server.Port,
                SessionId = sessionId,
                T3ReplyTimeout = TimeSpan.FromSeconds(5),
                T5ConnectSeparation = TimeSpan.Zero
            });
            rogueHost.Gem.S9ErrorReceived += (_, err) => s9Tcs.TrySetResult(err);
            await rogueHost.ConnectAsync();
            await rogueHost.SendRawAsync(stream, function, body, replyExpected: false);
            received = await s9Tcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }

        received.Function.ShouldBe(expectedS9Function);
        received.OffendingHeader.ShouldNotBeNull();
        received.OffendingHeader!.Value.Stream.ShouldBe(stream);
        received.OffendingHeader!.Value.Function.ShouldBe(function);
    }

    private static byte[] EncodeHsmsFrame(HsmsMessage msg)
    {
        var writer = new ArrayBufferWriter<byte>();
        new HsmsCodec().Encode(msg, writer);
        return writer.WrittenSpan.ToArray();
    }

    private static async Task<uint> ReadSystemBytesAsync(FaultInjectionConnectionContext ctx, CancellationToken ct)
    {
        var result = await ctx.PeerInput.ReadAsync(ct);
        byte[] frame = result.Buffer.ToArray();
        ctx.PeerInput.AdvanceTo(result.Buffer.End);
        return BinaryPrimitives.ReadUInt32BigEndian(frame.AsSpan(10, 4));
    }
}
