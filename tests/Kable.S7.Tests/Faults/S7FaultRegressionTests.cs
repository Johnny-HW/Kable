namespace Kable.S7.Tests.Faults;

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Kable.Engine;
using Kable.Exceptions;
using Kable.Generators;
using Kable.S7.Codecs;
using Kable.S7.Protocol;
using Kable.Testing.Faults;
using Xunit;

[S7DataBlock(55)]
public partial struct FaultRegressionDb55
{
    [S7Field(0, bitOffset: 0)] public bool Active { get; set; }
    [S7Field(0, bitOffset: 4)] public bool Alarm { get; set; }
    [S7Field(2)] public short CycleCount { get; set; }
    [S7Field(4)] public float Temperature { get; set; }
    [S7Field(8, maxLength: 10)] public string LotCode { get; set; }
}

public sealed class S7FaultRegressionTests
{
    [Fact]
    public async Task DribbleFaultPlan_OneByteChunks_RoundTripsGeneratedStructAndMultiVar()
    {
        var dribble = new DribbleFaultPlan(chunkSize: 1, applyToInbound: true, applyToOutbound: true);
        await using var context = new FaultInjectionConnectionContext(dribble);
        await using var responder = new S7FaultResponder(context) { ServerMaxPduSize = 64 };
        await using var session = new KableSession<S7Frame>(new FaultInjectionConnectionFactory(context), new S7Codec());
        await using var client = new S7Client(session, S7Options.ForCpu(S7CpuType.S7_1500, "127.0.0.1"));

        await client.ConnectAsync();

        var input = new FaultRegressionDb55
        {
            Active = true,
            Alarm = true,
            CycleCount = 314,
            Temperature = 72.5f,
            LotCode = "LOT_99"
        };

        await client.WriteStructAsync(FaultRegressionDb55.S7Codec, input);
        FaultRegressionDb55 output = await client.ReadStructAsync(FaultRegressionDb55.S7Codec);

        Assert.True(output.Active);
        Assert.True(output.Alarm);
        Assert.Equal((short)314, output.CycleCount);
        Assert.Equal(72.5f, output.Temperature);
        Assert.Equal("LOT_99", output.LotCode);

        await client.WriteMultipleVarsAsync(
        [
            S7WriteItem.FromAddress("DB10.DBB0", new byte[] { 0x01 }),
            S7WriteItem.FromAddress("DB10.DBB2", new byte[] { 0x02, 0x03, 0x04 }),
            S7WriteItem.FromAddress("DB10.DBB6", new byte[] { 0x05 })
        ]);

        IReadOnlyList<byte[]> multi = await client.ReadMultipleVarsAsync(
        [
            S7DataItem.FromAddress("DB10.DBB0", 1),
            S7DataItem.FromAddress("DB10.DBB2", 3),
            S7DataItem.FromAddress("DB10.DBB6", 1)
        ]);

        Assert.Equal(new byte[] { 0x01 }, multi[0]);
        Assert.Equal(new byte[] { 0x02, 0x03, 0x04 }, multi[1]);
        Assert.Equal(new byte[] { 0x05 }, multi[2]);
        Assert.True(dribble.InboundChunksEmitted > 10);
        Assert.True(dribble.OutboundChunksEmitted > 10);
    }

    [Fact]
    public async Task CoalesceFaultPlan_CombinesTwoS7FramesInSingleRead_CodecDecodesBoth()
    {
        var coalesce = new CoalesceFaultPlan(frameCount: 2, targetDirection: FaultDirection.Inbound);
        await using var context = new FaultInjectionConnectionContext(coalesce);
        var codec = new S7Codec();

        S7Frame frame1 = S7PduBuilder.BuildCotpConnectionConfirm(1, 2, 0x0100, 0x0102);
        S7Frame frame2 = S7PduBuilder.BuildSetupCommRequest(pduReference: 99, pduSize: 480, maxAmqCalling: 2, maxAmqCalled: 2);

        var writer1 = new System.Buffers.ArrayBufferWriter<byte>();
        codec.Encode(frame1, writer1);
        var writer2 = new System.Buffers.ArrayBufferWriter<byte>();
        codec.Encode(frame2, writer2);

        await context.WriteInboundAsync(writer1.WrittenMemory);
        await context.WriteInboundAsync(writer2.WrittenMemory);

        System.IO.Pipelines.ReadResult read = await context.Input.ReadAsync();
        System.Buffers.ReadOnlySequence<byte> seq = read.Buffer;

        Assert.True(codec.TryDecode(ref seq, out S7Frame decoded1));
        Assert.True(codec.TryDecode(ref seq, out S7Frame decoded2));
        Assert.True(seq.IsEmpty);
        context.Input.AdvanceTo(seq.Start);

        S7PduParser.ParseCotpConnectionConfirm(decoded1);
        Assert.True(decoded2.IsCotpData);
        Assert.Equal(1, coalesce.CoalescedFlushes);
    }

    [Fact]
    public async Task HalfOpenBlackholeFaultPlan_SilentBlackhole_ThrowsDeviceTimeout()
    {
        // Frame 1 = COTP CC, Frame 2 = SetupComm AckData; Frame 3 (ReadVar AckData) is blackholed.
        var blackhole = HalfOpenBlackholeFaultPlan.SilentAfterFrames(2, direction: FaultDirection.Inbound);
        await using var context = new FaultInjectionConnectionContext(blackhole);
        await using var responder = new S7FaultResponder(context);
        await using var session = new KableSession<S7Frame>(new FaultInjectionConnectionFactory(context), new S7Codec());
        var options = S7Options.ForCpu(S7CpuType.S7_1200, "127.0.0.1", timeout: TimeSpan.FromSeconds(2));
        await using var client = new S7Client(session, options);

        await client.ConnectAsync();
        client.DefaultTimeout = TimeSpan.FromMilliseconds(90);

        await Assert.ThrowsAsync<DeviceTimeoutException>(() => client.ReadBytesAsync("DB1.DBB0", 4));
        Assert.True(blackhole.BlackholeTriggered);
        Assert.True(blackhole.DroppedBytes > 0);
    }

    [Fact]
    public async Task HalfOpenBlackholeFaultPlan_TcpResetMidFrame_ThrowsDeviceDisconnected()
    {
        // COTP CC (22B) + SetupComm (27B) = 49 bytes; inject RST at byte 54 (mid-ReadVar reply)
        var reset = HalfOpenBlackholeFaultPlan.TcpResetAfterBytes(54, direction: FaultDirection.Inbound);
        await using var context = new FaultInjectionConnectionContext(reset);
        await using var responder = new S7FaultResponder(context);
        await using var session = new KableSession<S7Frame>(new FaultInjectionConnectionFactory(context), new S7Codec());
        var options = S7Options.ForCpu(S7CpuType.S7_300, "127.0.0.1", timeout: TimeSpan.FromSeconds(2));
        await using var client = new S7Client(session, options);

        await client.ConnectAsync();

        await Assert.ThrowsAsync<DeviceDisconnectedException>(() => client.ReadBytesAsync("DB1.DBB0", 8));
        Assert.True(reset.ResetInjected);
    }

    [Fact]
    public async Task LateReplyFaultPlan_ExceedingTimeout_ThrowsDeviceTimeout()
    {
        // Write 1 = COTP CC, Write 2 = SetupComm AckData, Write 3 = ReadVar AckData delayed beyond 60ms timeout.
        var late = new LateReplyFaultPlan(TimeSpan.FromMilliseconds(250), triggerOnWrite: 3);
        await using var context = new FaultInjectionConnectionContext(late);
        await using var responder = new S7FaultResponder(context);
        await using var session = new KableSession<S7Frame>(new FaultInjectionConnectionFactory(context), new S7Codec());
        var options = S7Options.ForCpu(S7CpuType.S7_400, "127.0.0.1", timeout: TimeSpan.FromSeconds(2));
        await using var client = new S7Client(session, options);

        await client.ConnectAsync();
        client.DefaultTimeout = TimeSpan.FromMilliseconds(60);

        await Assert.ThrowsAsync<DeviceTimeoutException>(() => client.ReadBytesAsync("DB1.DBB0", 4));
        Assert.Equal(1, late.DelayedCount);
    }
}
