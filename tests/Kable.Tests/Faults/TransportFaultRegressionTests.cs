namespace Kable.Tests.Faults;

using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.IO.Ports;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Kable.Codecs;
using Kable.Engine;
using Kable.Exceptions;
using Kable.Simple;
using Kable.Simple.Reconnecting;
using Kable.Testing.Faults;
using Kable.Transports;
using Shouldly;
using Common.Testing.Traits;
using Xunit;
using static Kable.Tests.Faults.TransportFaultTestHelpers;

[Trait(TestCategories.Category, TestCategories.Integration)]
public sealed class TransportFaultRegressionTests
{
    [Fact]
    public async Task KableSession_AsciiLineCodec_DribbleAndWireFixture_RoundTripsExchanges()
    {
        var dribble = new DribbleFaultPlan(chunkSize: 1, applyToInbound: true, applyToOutbound: true, yieldBetweenChunks: false);
        var player = new WireFixturePlayer()
            .AddExchange(Encoding.ASCII.GetBytes("IDN?\n"), Encoding.ASCII.GetBytes("KABLE-SIM\n"))
            .AddExchange("52 45 41 44 0A", "56 41 4C 3A 34 32 0A");

        await using var context = new FaultInjectionConnectionContext(dribble);
        await using var session = new KableSession<string>(new FaultInjectionConnectionFactory(context), new AsciiLineCodec());
        await session.StartAsync();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Task<WireReplayResult> replayTask = player.ReplayAsync(context, cts.Token);

        string idn = await session.RequestAsync<string>("IDN?", TimeSpan.FromSeconds(3), cts.Token);
        string read = await session.RequestAsync<string>("READ", TimeSpan.FromSeconds(3), cts.Token);
        WireReplayResult replay = await replayTask;

        idn.ShouldBe("KABLE-SIM");
        read.ShouldBe("VAL:42");
        replay.ExchangesCompleted.ShouldBe(2);
        dribble.InboundChunksEmitted.ShouldBeGreaterThan(2);
        dribble.OutboundChunksEmitted.ShouldBeGreaterThan(2);
    }

    [Fact]
    public async Task KableSession_AsciiLineCodec_CoalescedAlarmAndReply_RoutesBothCleanly()
    {
        var coalesce = new CoalesceFaultPlan(frameCount: 2, frameDelimiter: (byte)'\n');
        await using var context = new FaultInjectionConnectionContext(coalesce);
        await using var session = new KableSession<string>(new FaultInjectionConnectionFactory(context), new AsciiLineCodec());
        await session.StartAsync();

        var autonomous = new List<string>();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var streamTask = Task.Run(async () =>
        {
            await foreach (string line in session.Stream.WithCancellation(cts.Token))
            {
                autonomous.Add(line);
                if (autonomous.Count == 1)
                {
                    break;
                }
            }
        }, cts.Token);

        var peerTask = Task.Run(async () =>
        {
            string cmd = await ReadAsciiLineAsync(context.PeerInput, cts.Token);
            cmd.ShouldBe("STATUS?");
            await context.WriteInboundAsync(Encoding.ASCII.GetBytes("$ALARM:TEMP\n"), cts.Token);
            await context.WriteInboundAsync(Encoding.ASCII.GetBytes("OK:READY\n"), cts.Token);
        }, cts.Token);

        string reply = await session.RequestAsync<string>("STATUS?", TimeSpan.FromSeconds(3), cts.Token);
        await Task.WhenAll(peerTask, streamTask);

        reply.ShouldBe("OK:READY");
        autonomous.ShouldBe(new[] { "$ALARM:TEMP" });
        coalesce.CoalescedFlushes.ShouldBe(1);
    }

    [Fact]
    public async Task KableSession_FifoFailFast_LateReplyTimeout_TearsDownAndRejectsNextRequest()
    {
        var latePlan = new LateReplyFaultPlan(delay: TimeSpan.FromMilliseconds(220), deliverAfterDelay: true);
        await using var context = new FaultInjectionConnectionContext(latePlan);
        await using var session = new KableSession<string>(new FaultInjectionConnectionFactory(context), new AsciiLineCodec());
        await session.StartAsync();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var peerTask = Task.Run(async () =>
        {
            string cmd = await ReadAsciiLineAsync(context.PeerInput, cts.Token);
            await context.WriteInboundAsync(Encoding.ASCII.GetBytes($"LATE:{cmd}\n"), cts.Token);
        }, cts.Token);

        Func<Task> firstAct = async () => await session.RequestAsync<string>("PING_1", TimeSpan.FromMilliseconds(50), cts.Token);
        await Should.ThrowAsync<DeviceTimeoutException>(firstAct);

        session.IsConnected.ShouldBeFalse();

        Func<Task> secondAct = async () => await session.RequestAsync<string>("PING_2", TimeSpan.FromMilliseconds(200), cts.Token);
        await Should.ThrowAsync<DeviceDisconnectedException>(secondAct);

        await peerTask;
        latePlan.DelayedCount.ShouldBe(1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task KableSession_FifoFailFast_HalfOpenFaults_FailAndDisconnect(bool tcpReset)
    {
        HalfOpenBlackholeFaultPlan fault = tcpReset
            ? HalfOpenBlackholeFaultPlan.TcpResetAfterBytes(4, reason: "Simulated transport RST")
            : HalfOpenBlackholeFaultPlan.SilentAfterFrames(0, frameDelimiter: (byte)'\n');

        await using var context = new FaultInjectionConnectionContext(fault);
        await using var session = new KableSession<string>(new FaultInjectionConnectionFactory(context), new AsciiLineCodec());
        await session.StartAsync();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var peerTask = Task.Run(async () =>
        {
            _ = await ReadAsciiLineAsync(context.PeerInput, cts.Token);
            await context.WriteInboundAsync(Encoding.ASCII.GetBytes("DROPPED_REPLY\n"), cts.Token);
        }, cts.Token);

        Func<Task> act = async () => await session.RequestAsync<string>("CMD", TimeSpan.FromMilliseconds(80), cts.Token);
        if (tcpReset)
        {
            var ex = await Should.ThrowAsync<DeviceDisconnectedException>(act);
            var ioEx = ex.InnerException.ShouldBeOfType<IOException>();
            ioEx.Message.ShouldBe("Simulated transport RST");
            fault.ResetInjected.ShouldBeTrue();
        }
        else
        {
            await Should.ThrowAsync<DeviceTimeoutException>(act);
            fault.BlackholeTriggered.ShouldBeTrue();
            fault.DroppedBytes.ShouldBeGreaterThan(0);
        }

        await peerTask;
        session.IsConnected.ShouldBeFalse();
    }

    [Fact]
    public async Task SerialPortConnectionContext_StreamIoFault_DisconnectsSessionWithDeviceDisconnected()
    {
        using var port = new SerialPort("COM9");
        using var stream = new BlockingThenFaultingStream(new IOException("USB serial cable unplugged"));
        var serialContext = new SerialPortConnectionContext(
            port,
            stream,
            ownsStream: false,
            new SerialPortOptions { AbortOnSerialError = true });

        await using var session = new KableSession<string>(new SingleUseConnectionFactory(serialContext), new AsciiLineCodec());
        await session.StartAsync();

        Func<Task> act = () => session.RequestAsync<string>("AT", TimeSpan.FromSeconds(2)).AsTask();
        Task requestTask = act();
        stream.TriggerReadFault();

        await Should.ThrowAsync<DeviceDisconnectedException>(() => requestTask);
        session.IsConnected.ShouldBeFalse();
    }

    [Fact]
    public async Task ReconnectingKableClient_HalfOpenReset_RecoversFreshSessionWithoutReplayingFailedQuery()
    {
        var resetFault = HalfOpenBlackholeFaultPlan.TcpResetAfterBytes(3, reason: "Peer link reset");
        await using var firstContext = new FaultInjectionConnectionContext(resetFault);
        await using var secondContext = new FaultInjectionConnectionContext();

        var firstPeerTask = Task.Run(async () =>
        {
            _ = await ReadAsciiLineAsync(firstContext.PeerInput, CancellationToken.None);
            await firstContext.WriteInboundAsync(Encoding.ASCII.GetBytes("PARTIAL_REPLY\n"));
        });

        var secondPlayer = new WireFixturePlayer()
            .AddExchange(Encoding.ASCII.GetBytes("PING\n"), Encoding.ASCII.GetBytes("PONG\n"));
        Task<WireReplayResult>? secondReplayTask = null;

        int attempts = 0;
        var reconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reconnectOptions = new ReconnectOptions
        {
            MaxAttempts = 3,
            RetryDelay = TimeSpan.FromMilliseconds(20),
            ConnectTimeout = TimeSpan.FromSeconds(2)
        };

        using var replayCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var client = await ReconnectingKableClient.OpenAsync(async ct =>
        {
            int attempt = Interlocked.Increment(ref attempts);
            FaultInjectionConnectionContext target = attempt == 1 ? firstContext : secondContext;
            if (attempt > 1)
            {
                secondReplayTask = secondPlayer.ReplayAsync(secondContext, replayCts.Token);
            }

            var session = new KableSession<string>(new FaultInjectionConnectionFactory(target), new AsciiLineCodec());
            return await KableSimple.FromSessionAsync(session, ct: ct);
        }, reconnectOptions);

        client.Reconnected += () => reconnected.TrySetResult();

        Func<Task> failedQuery = async () => await client.QueryAsync("LOST_CMD", TimeSpan.FromSeconds(2));
        await Should.ThrowAsync<DeviceDisconnectedException>(failedQuery);
        await firstPeerTask;
        resetFault.ResetInjected.ShouldBeTrue();

        await reconnected.Task.WaitAsync(TimeSpan.FromSeconds(3));
        client.IsConnected.ShouldBeTrue();

        string recoveredReply = await client.QueryAsync("PING", TimeSpan.FromSeconds(2));
        recoveredReply.ShouldBe("PONG");
        var replayTask = secondReplayTask.ShouldNotBeNull();
        WireReplayResult replay = await replayTask;
        replay.ExchangesCompleted.ShouldBe(1);
    }
}
