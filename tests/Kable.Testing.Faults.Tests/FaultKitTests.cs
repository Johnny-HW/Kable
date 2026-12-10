namespace Kable.Testing.Faults.Tests;

using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Kable.Codecs;
using Kable.Core;
using Kable.Engine;
using Kable.Exceptions;
using Kable.Testing.Faults;
using Xunit;

public sealed class FaultKitTests
{
    [Fact]
    public async Task DribbleFaultPlan_SplitsInboundAndOutboundIntoSingleBytes_SessionStillDecodesFrames()
    {
        var dribble = new DribbleFaultPlan(chunkSize: 1, applyToInbound: true, applyToOutbound: true);
        await using var context = new FaultInjectionConnectionContext(dribble);
        var factory = new FaultInjectionConnectionFactory(context);
        await using var session = new KableSession<string>(factory, new AsciiLineCodec());

        await session.StartAsync();

        var peerTask = Task.Run(async () =>
        {
            string line = await ReadAsciiLineAsync(context.PeerInput);
            await context.WriteInboundAsync(Encoding.ASCII.GetBytes($"ACK:{line}\n"));
        });

        string response = await session.RequestAsync<string>("PING_DRIBBLE", TimeSpan.FromSeconds(3));
        await peerTask;

        response.Should().Be("ACK:PING_DRIBBLE");
        dribble.InboundChunksEmitted.Should().BeGreaterThan(1);
        dribble.OutboundChunksEmitted.Should().BeGreaterThan(1);
    }

    [Fact]
    public async Task CoalesceFaultPlan_CombinesMultipleFramesIntoSingleFlush_SessionDecodesAllFrames()
    {
        var coalesce = new CoalesceFaultPlan(frameCount: 3, frameDelimiter: (byte)'\n');
        await using var context = new FaultInjectionConnectionContext(coalesce);
        var factory = new FaultInjectionConnectionFactory(context);
        await using var session = new KableSession<string>(factory, new AsciiLineCodec());

        await session.StartAsync();

        var autonomous = new List<string>();
        using var readCts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var streamTask = Task.Run(async () =>
        {
            await foreach (string msg in session.Stream.WithCancellation(readCts.Token))
            {
                autonomous.Add(msg);
                if (autonomous.Count == 3)
                {
                    break;
                }
            }
        });

        await context.WriteInboundAsync(Encoding.ASCII.GetBytes("$EVT_1\n"));
        await context.WriteInboundAsync(Encoding.ASCII.GetBytes("$EVT_2\n"));
        await context.WriteInboundAsync(Encoding.ASCII.GetBytes("$EVT_3\n"));

        await streamTask;

        autonomous.Should().Equal("$EVT_1", "$EVT_2", "$EVT_3");
        coalesce.CoalescedFlushes.Should().Be(1);
    }

    [Fact]
    public async Task HalfOpenBlackholeFaultPlan_SilentBlackhole_CausesTimeoutAndFailsFast()
    {
        var blackhole = HalfOpenBlackholeFaultPlan.SilentAfterFrames(1, frameDelimiter: (byte)'\n');
        await using var context = new FaultInjectionConnectionContext(blackhole);
        var factory = new FaultInjectionConnectionFactory(context);
        await using var session = new KableSession<string>(factory, new AsciiLineCodec());

        await session.StartAsync();

        var peerTask = Task.Run(async () =>
        {
            _ = await ReadAsciiLineAsync(context.PeerInput);
            await context.WriteInboundAsync(Encoding.ASCII.GetBytes("OK_1\n"));

            _ = await ReadAsciiLineAsync(context.PeerInput);
            await context.WriteInboundAsync(Encoding.ASCII.GetBytes("DROPPED_2\n"));
        });

        string first = await session.RequestAsync<string>("REQ_1", TimeSpan.FromSeconds(2));
        first.Should().Be("OK_1");

        Func<Task> act = async () => await session.RequestAsync<string>("REQ_2", TimeSpan.FromMilliseconds(80));
        await act.Should().ThrowAsync<DeviceTimeoutException>();

        await peerTask;
        blackhole.DroppedBytes.Should().BeGreaterThan(0);
        session.IsConnected.Should().BeFalse();
    }

    [Fact]
    public async Task HalfOpenBlackholeFaultPlan_MidFrameTcpReset_DisconnectsWithIOException()
    {
        var resetPlan = HalfOpenBlackholeFaultPlan.TcpResetAfterBytes(4, reason: "Simulated RST");
        await using var context = new FaultInjectionConnectionContext(resetPlan);
        var factory = new FaultInjectionConnectionFactory(context);
        await using var session = new KableSession<string>(factory, new AsciiLineCodec());

        await session.StartAsync();

        var peerTask = Task.Run(async () =>
        {
            _ = await ReadAsciiLineAsync(context.PeerInput);
            await context.WriteInboundAsync(Encoding.ASCII.GetBytes("PARTIAL_FRAME_WITHOUT_END\n"));
        });

        Func<Task> act = async () => await session.RequestAsync<string>("REQ_RST", TimeSpan.FromSeconds(2));
        var ex = await act.Should().ThrowAsync<DeviceDisconnectedException>();

        await peerTask;
        resetPlan.ResetInjected.Should().BeTrue();
        resetPlan.PassedBytes.Should().Be(4);
        ex.Which.InnerException.Should().BeOfType<IOException>()
            .Which.Message.Should().Be("Simulated RST");
    }

    [Fact]
    public async Task LateReplyFaultPlan_DelaysBeyondTimeout_ProvesFifoFailFastTeardown()
    {
        var latePlan = new LateReplyFaultPlan(delay: TimeSpan.FromMilliseconds(500), deliverAfterDelay: true);
        await using var context = new FaultInjectionConnectionContext(latePlan);
        var factory = new FaultInjectionConnectionFactory(context);
        await using var session = new KableSession<string>(factory, new AsciiLineCodec());

        await session.StartAsync();

        var peerTask = Task.Run(async () =>
        {
            string cmd = await ReadAsciiLineAsync(context.PeerInput);
            await context.WriteInboundAsync(Encoding.ASCII.GetBytes($"LATE_{cmd}\n"));
        });

        Func<Task> firstAct = async () => await session.RequestAsync<string>("CMD_1", TimeSpan.FromMilliseconds(150));
        await firstAct.Should().ThrowAsync<DeviceTimeoutException>();

        session.IsConnected.Should().BeFalse();

        Func<Task> secondAct = async () => await session.RequestAsync<string>("CMD_2", TimeSpan.FromMilliseconds(500));
        await secondAct.Should().ThrowAsync<DeviceDisconnectedException>();

        await peerTask;
        latePlan.DelayedCount.Should().Be(1);
    }

    [Fact]
    public async Task CoalesceFaultPlan_TightLoopBinaryWritesWithoutDelimiter_NeverHangs()
    {
        var coalesce = new CoalesceFaultPlan(frameCount: 2, frameDelimiter: null);
        await using var context = new FaultInjectionConnectionContext(coalesce);
        byte[] frame = [0x01, 0x02, 0x03, 0x04];

        for (int i = 0; i < 20; i++)
        {
            await context.WriteInboundAsync(frame);
        }

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        int totalRead = 0;
        while (totalRead < 80)
        {
            var read = await context.Input.ReadAsync(cts.Token);
            totalRead += (int)read.Buffer.Length;
            context.Input.AdvanceTo(read.Buffer.End);
        }

        totalRead.Should().Be(80);
        coalesce.CoalescedFlushes.Should().Be(10);
    }

    internal static async Task<string> ReadAsciiLineAsync(System.IO.Pipelines.PipeReader reader)
    {
        while (true)
        {
            var result = await reader.ReadAsync();
            var buffer = result.Buffer;
            var seqReader = new SequenceReader<byte>(buffer);
            if (seqReader.TryReadTo(out ReadOnlySequence<byte> line, (byte)'\n'))
            {
                string text = Encoding.ASCII.GetString(line.ToArray());
                reader.AdvanceTo(seqReader.Position);
                return text;
            }

            reader.AdvanceTo(buffer.Start, buffer.End);
            if (result.IsCompleted)
            {
                throw new EndOfStreamException("Unexpected end of stream before newline.");
            }
        }
    }
}
