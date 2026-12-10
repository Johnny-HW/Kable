namespace Kable.Testing.Faults.Tests;

using System;
using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Kable.Codecs;
using Kable.Engine;
using Kable.Exceptions;
using Kable.Testing.Faults;
using Xunit;

public sealed class WireFixtureAndPipelineTests
{
    [Fact]
    public async Task CoalesceFaultPlan_DeliversMultipleFramesInSinglePipeReadResult()
    {
        var coalesce = new CoalesceFaultPlan(frameCount: 2, frameDelimiter: (byte)'\n');
        await using var context = new FaultInjectionConnectionContext(coalesce);

        await context.WriteInboundAsync(Encoding.ASCII.GetBytes("A\n"));
        await context.WriteInboundAsync(Encoding.ASCII.GetBytes("B\n"));

        ReadResult read = await context.Input.ReadAsync();
        string combined = Encoding.ASCII.GetString(read.Buffer.ToArray());
        context.Input.AdvanceTo(read.Buffer.End);

        combined.Should().Be("A\nB\n");
        coalesce.CoalescedFlushes.Should().Be(1);
    }

    [Fact]
    public async Task LateReplyFaultPlan_CidSessionStaysAliveAndDeliversLateReplyWithoutCorruptingNextRequest()
    {
        var latePlan = new LateReplyFaultPlan(delay: TimeSpan.FromMilliseconds(300), deliverAfterDelay: true, triggerOnWrite: 1);
        await using var context = new FaultInjectionConnectionContext(latePlan);
        var factory = new FaultInjectionConnectionFactory(context);
        await using var session = new KableSession<string>(factory, new CidLineCodec());

        await session.StartAsync();

        var peerTask = Task.Run(async () =>
        {
            string req1 = await FaultKitTests.ReadAsciiLineAsync(context.PeerInput);
            await context.WriteInboundAsync(Encoding.ASCII.GetBytes(req1.Replace("REQ", "RESP", StringComparison.Ordinal) + "\n"));

            string req2 = await FaultKitTests.ReadAsciiLineAsync(context.PeerInput);
            await context.WriteInboundAsync(Encoding.ASCII.GetBytes(req2.Replace("REQ", "RESP", StringComparison.Ordinal) + "\n"));
        });

        Func<Task> timedOut = async () => await session.RequestAsync<string>("CID:1:REQ", TimeSpan.FromMilliseconds(100));
        await timedOut.Should().ThrowAsync<DeviceTimeoutException>();
        session.IsConnected.Should().BeTrue();

        await Task.Delay(320);
        string second = await session.RequestAsync<string>("CID:2:REQ", TimeSpan.FromSeconds(2));
        await peerTask;

        second.Should().Be("CID:2:RESP");
        latePlan.DeliveredLateCount.Should().Be(1);
    }

    [Fact]
    public async Task WireFixturePlayer_ReplaysHexAndByteExchanges_ThroughComposableFaultPlans()
    {
        var player = new WireFixturePlayer()
            .AddExchange("52 45 51 5F 31 0A", "41 43 4B 5F 31 0A")
            .AddExchange(Encoding.ASCII.GetBytes("REQ_2\n"), Encoding.ASCII.GetBytes("ACK_2\n"));

        var late = new LateReplyFaultPlan(delay: TimeSpan.FromMilliseconds(15), deliverAfterDelay: true, triggerOnWrite: 1);
        var dribble = new DribbleFaultPlan(chunkSize: 2, applyToOutbound: false);
        await using var context = new FaultInjectionConnectionContext(late, dribble);
        var factory = new FaultInjectionConnectionFactory(context);
        await using var session = new KableSession<string>(factory, new AsciiLineCodec());

        await session.StartAsync();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Task<WireReplayResult> replayTask = player.ReplayAsync(context, cts.Token);

        string r1 = await session.RequestAsync<string>("REQ_1", TimeSpan.FromSeconds(3));
        string r2 = await session.RequestAsync<string>("REQ_2", TimeSpan.FromSeconds(3));
        WireReplayResult summary = await replayTask;

        r1.Should().Be("ACK_1");
        r2.Should().Be("ACK_2");
        summary.ExchangesCompleted.Should().Be(2);
        summary.BytesReceived.Should().Be(12);
        summary.BytesSent.Should().Be(12);
        dribble.InboundChunksEmitted.Should().Be(6);
    }

    [Fact]
    public void WireFixturePlayer_ParseHex_SupportsPrefixesAndSeparatorsAndRejectsInvalidInput()
    {
        byte[] parsed = WireFixturePlayer.ParseHex("0x01 0x03-00:00\n00 02 C4 0B");
        parsed.Should().Equal(0x01, 0x03, 0x00, 0x00, 0x00, 0x02, 0xC4, 0x0B);
        WireFixturePlayer.FormatHex(parsed).Should().Be("01 03 00 00 00 02 C4 0B");

        Action odd = () => WireFixturePlayer.ParseHex("ABC");
        Action badChar = () => WireFixturePlayer.ParseHex("ZZ");
        odd.Should().Throw<FormatException>();
        badChar.Should().Throw<FormatException>();
    }

    private sealed class CidLineCodec : IProtocolCodec<string>
    {
        public bool SupportsCorrelationId => true;

        public void Encode(string message, IBufferWriter<byte> output)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(message + "\n");
            output.Write(bytes);
        }

        public bool TryDecode(ref ReadOnlySequence<byte> buffer, out string message)
        {
            var reader = new SequenceReader<byte>(buffer);
            if (reader.TryReadTo(out ReadOnlySequence<byte> line, (byte)'\n'))
            {
                message = Encoding.ASCII.GetString(line.ToArray());
                buffer = buffer.Slice(reader.Position);
                return true;
            }

            message = string.Empty;
            return false;
        }

        public string? ExtractCorrelationId(string message)
        {
            if (!message.StartsWith("CID:", StringComparison.Ordinal))
            {
                return null;
            }

            int colon = message.IndexOf(':', 4);
            return colon > 4 ? message.Substring(4, colon - 4) : null;
        }

        public bool IsAutonomousMessage(string message) => false;
    }
}
