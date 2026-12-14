namespace Kable.Xgt.Tests.Faults;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Common.Testing.Traits;
using Kable.Core.Plc;
using Kable.Engine;
using Kable.Exceptions;
using Kable.Testing.Faults;
using Kable.Xgt;
using Kable.Xgt.Codecs;
using Kable.Xgt.Protocol;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Integration)]
public sealed class XgtFaultRegressionTests
{
    [Theory]
    [InlineData(1399, 1)]
    [InlineData(1400, 1)]
    [InlineData(1401, 2)]
    public async Task ContinuousBytes_BoundaryChunking_SplitsAt1400Bytes(int byteCount, int expectedFramesPerOp)
    {
        await using var ctx = new FaultInjectionConnectionContext();
        await using var responder = new MockXgtFaultResponder(ctx);
        await using var session = new KableSession<XgtFrame>(new FaultInjectionConnectionFactory(ctx), new XgtCodec());
        await using var client = new XgtClient(session, new XgtOptions());
        await client.ConnectAsync();

        byte[] data = new byte[byteCount];
        for (int i = 0; i < byteCount; i++) data[i] = (byte)(i & 0xFF);

        await client.WriteBytesAsync("%DB100", data);
        responder.ReceivedFrames.Count.ShouldBe(expectedFramesPerOp);

        byte[] actual = await client.ReadBytesAsync("%DB100", byteCount);
        responder.ReceivedFrames.Count.ShouldBe(expectedFramesPerOp * 2);
        actual.ShouldBe(data);
    }

    [Fact]
    public async Task ContinuousWords_Over700Words_ChunksAndAdvancesWordOffset()
    {
        await using var ctx = new FaultInjectionConnectionContext();
        await using var responder = new MockXgtFaultResponder(ctx);
        await using var session = new KableSession<XgtFrame>(new FaultInjectionConnectionFactory(ctx), new XgtCodec());
        await using var client = new XgtClient(session, new XgtOptions());
        await client.ConnectAsync();

        ushort[] words = new ushort[701];
        for (int i = 0; i < words.Length; i++) words[i] = (ushort)(i + 100);

        await client.WriteWordsAsync("%MW100", words);
        responder.ReceivedFrames.Count.ShouldBe(2);

        ushort[] readBack = await client.ReadWordsAsync("%MW100", words.Length);
        responder.ReceivedFrames.Count.ShouldBe(4);
        readBack.ShouldBe(words);
    }

    [Fact]
    public void XgtVariable_OffsetArithmetic_HandlesBitByteWordDWordLWord()
    {
        XgtVariable.Parse("%MB100").AddBytes(5).ToByteDeviceString().ShouldBe("%MB105");
        XgtVariable.Parse("%MW100").AddBytes(1400).ToByteDeviceString().ShouldBe("%MB1600");
        XgtVariable.Parse("%MW100").AddWords(3).ToVariableString().ShouldBe("%MW103");
        XgtVariable.Parse("%DD10").AddBytes(1400).ToByteDeviceString().ShouldBe("%DB1440");
        XgtVariable.Parse("%DL5").AddBytes(1400).ToByteDeviceString().ShouldBe("%DB1440");
        XgtVariable.Parse("%MX16").AddBytes(1400).ToByteDeviceString().ShouldBe("%MB1402");
    }

    [Theory]
    [InlineData(16, 1)]
    [InlineData(17, 2)]
    public async Task IndividualReadWrite_Exceeding16Blocks_BatchesAtMax16(int blockCount, int expectedFramesPerOp)
    {
        await using var ctx = new FaultInjectionConnectionContext();
        await using var responder = new MockXgtFaultResponder(ctx);
        await using var session = new KableSession<XgtFrame>(new FaultInjectionConnectionFactory(ctx), new XgtCodec());
        await using var client = new XgtClient(session, new XgtOptions());
        await client.ConnectAsync();

        var variables = new List<string>(blockCount);
        var items = new List<(string Variable, ReadOnlyMemory<byte> Data)>(blockCount);
        for (int i = 0; i < blockCount; i++)
        {
            string v = $"%MW{10 + i}";
            variables.Add(v);
            items.Add((v, new byte[] { (byte)(i + 1), (byte)(i + 0x20) }));
        }

        await client.WriteIndividualAsync(items);
        responder.ReceivedFrames.Count.ShouldBe(expectedFramesPerOp);

        byte[][] results = await client.ReadIndividualAsync(variables);
        responder.ReceivedFrames.Count.ShouldBe(expectedFramesPerOp * 2);
        results.Length.ShouldBe(blockCount);
        for (int i = 0; i < blockCount; i++)
        {
            results[i].ShouldBe(items[i].Data.ToArray());
        }
    }

    [Fact]
    public async Task FaultPlans_DribbleCoalesceHalfOpenAndLateReply_BehaveAsExpected()
    {
        var dribble = new DribbleFaultPlan(chunkSize: 1);
        await using (var ctx = new FaultInjectionConnectionContext(dribble))
        await using (var responder = new MockXgtFaultResponder(ctx))
        await using (var session = new KableSession<XgtFrame>(new FaultInjectionConnectionFactory(ctx), new XgtCodec()))
        await using (var client = new XgtClient(session, new XgtOptions()))
        {
            await client.ConnectAsync();
            await client.WriteWordsAsync("%MW50", new ushort[] { 0x1234, 0xABCD });
            (await client.ReadWordsAsync("%MW50", 2)).ShouldBe(new ushort[] { 0x1234, 0xABCD });
            dribble.InboundChunksEmitted.ShouldBeGreaterThan(4);
        }

        var coalesce = new CoalesceFaultPlan(frameCount: 2, targetDirection: FaultDirection.Inbound);
        await using (var ctx = new FaultInjectionConnectionContext(coalesce))
        await using (var responder = new MockXgtFaultResponder(ctx))
        await using (var session = new KableSession<XgtFrame>(new FaultInjectionConnectionFactory(ctx), new XgtCodec()))
        await using (var client = new XgtClient(session, new XgtOptions()))
        {
            await client.ConnectAsync();
            responder.SetVariableDelay("%MW10", TimeSpan.FromMilliseconds(40));
            await Task.WhenAll(
                client.WriteWordsAsync("%MW0", new ushort[] { 11, 22 }),
                client.WriteWordsAsync("%MW10", new ushort[] { 33, 44 }));
            Task<ushort[]> r1 = client.ReadWordsAsync("%MW0", 2);
            Task<ushort[]> r2 = client.ReadWordsAsync("%MW10", 2);
            ushort[][] readResults = await Task.WhenAll(r1, r2);
            coalesce.CoalescedFlushes.ShouldBeGreaterThanOrEqualTo(2);
            readResults[0].ShouldBe(new ushort[] { 11, 22 });
            readResults[1].ShouldBe(new ushort[] { 33, 44 });
        }

        var tcpReset = HalfOpenBlackholeFaultPlan.TcpResetAfterFrames(frames: 0, midFrameBytes: 8);
        await using (var ctx = new FaultInjectionConnectionContext(tcpReset))
        await using (var responder = new MockXgtFaultResponder(ctx))
        await using (var session = new KableSession<XgtFrame>(new FaultInjectionConnectionFactory(ctx), new XgtCodec()))
        await using (var client = new XgtClient(session, new XgtOptions { Timeout = TimeSpan.FromSeconds(2) }))
        {
            await client.ConnectAsync();
            await Should.ThrowAsync<DeviceDisconnectedException>(() => client.ReadWordsAsync("%MW0", 1));
            tcpReset.ResetInjected.ShouldBeTrue();
        }

        var lateReply = new LateReplyFaultPlan(TimeSpan.FromMilliseconds(250), deliverAfterDelay: true, triggerOnWrite: 1);
        await using (var ctx = new FaultInjectionConnectionContext(lateReply))
        await using (var responder = new MockXgtFaultResponder(ctx))
        await using (var session = new KableSession<XgtFrame>(new FaultInjectionConnectionFactory(ctx), new XgtCodec()))
        await using (var client = new XgtClient(session, new XgtOptions { Timeout = TimeSpan.FromMilliseconds(60) }))
        {
            await client.ConnectAsync();
            await Should.ThrowAsync<DeviceTimeoutException>(() => client.ReadWordsAsync("%MW0", 1));
            client.DefaultTimeout = TimeSpan.FromSeconds(2);
            await client.WriteWordsAsync("%MW1", new ushort[] { 77 });
            (await client.ReadWordsAsync("%MW1", 1)).ShouldBe(new ushort[] { 77 });
        }
    }

    [Fact]
    public async Task XgtPlcTagAccessor_ValidAndErrorTargets_ImplementsNonThrowingContract()
    {
        await using var ctx = new FaultInjectionConnectionContext();
        await using var responder = new MockXgtFaultResponder(ctx);
        responder.InjectError("%MB1998", errorStatus: 0xFFFF, errorCode: 0x0011);
        responder.InjectError("%MW999", errorStatus: 0xFFFF, errorCode: 0x0022);
        await using var session = new KableSession<XgtFrame>(new FaultInjectionConnectionFactory(ctx), new XgtCodec());
        await using var client = new XgtClient(session, new XgtOptions());
        await client.ConnectAsync();

        IPlcTagAccessor accessor = new XgtPlcTagAccessor(client);
        (await accessor.TryWriteAsync("%MW10", 0x12345678)).IsSuccess.ShouldBeTrue();
        PlcReadResult<int> readInt = await accessor.TryReadAsync<int>("%MW10");
        readInt.IsSuccess.ShouldBeTrue();
        readInt.Value.ShouldBe(0x12345678);

        (await accessor.TryWriteAsync("%MX20", true)).IsSuccess.ShouldBeTrue();
        (await accessor.TryReadAsync<bool>("%MX20")).Value.ShouldBeTrue();

        PlcReadResult<byte[]> bytes = await accessor.TryReadBytesAsync("%MW10", 4);
        bytes.IsSuccess.ShouldBeTrue();
        bytes.Value.ShouldBe(new byte[] { 0x78, 0x56, 0x34, 0x12 });

        PlcReadResult<ushort> err = await accessor.TryReadAsync<ushort>("%MW999");
        err.IsSuccess.ShouldBeFalse();
        err.ErrorCode.ShouldBe("0x0011");
    }
}
