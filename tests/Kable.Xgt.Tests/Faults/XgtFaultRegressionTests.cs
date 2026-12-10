namespace Kable.Xgt.Tests.Faults;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Core.Plc;
using Kable.Engine;
using Kable.Exceptions;
using Kable.Testing.Faults;
using Kable.Xgt;
using Kable.Xgt.Codecs;
using Kable.Xgt.Protocol;
using Xunit;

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
        Assert.Equal(expectedFramesPerOp, responder.ReceivedFrames.Count);

        byte[] actual = await client.ReadBytesAsync("%DB100", byteCount);
        Assert.Equal(expectedFramesPerOp * 2, responder.ReceivedFrames.Count);
        Assert.Equal(data, actual);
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
        Assert.Equal(2, responder.ReceivedFrames.Count);

        ushort[] readBack = await client.ReadWordsAsync("%MW100", words.Length);
        Assert.Equal(4, responder.ReceivedFrames.Count);
        Assert.Equal(words, readBack);
    }

    [Fact]
    public void XgtVariable_OffsetArithmetic_HandlesBitByteWordDWordLWord()
    {
        Assert.Equal("%MB105", XgtVariable.Parse("%MB100").AddBytes(5).ToByteDeviceString());
        Assert.Equal("%MB1600", XgtVariable.Parse("%MW100").AddBytes(1400).ToByteDeviceString());
        Assert.Equal("%MW103", XgtVariable.Parse("%MW100").AddWords(3).ToVariableString());
        Assert.Equal("%DB1440", XgtVariable.Parse("%DD10").AddBytes(1400).ToByteDeviceString());
        Assert.Equal("%DB1440", XgtVariable.Parse("%DL5").AddBytes(1400).ToByteDeviceString());
        Assert.Equal("%MB1402", XgtVariable.Parse("%MX16").AddBytes(1400).ToByteDeviceString());
    }

    [Theory]
    [InlineData(16, 1)]
    [InlineData(17, 2)]
    public async Task IndividualReadWrite_BatchesAtMax16Blocks(int blockCount, int expectedFramesPerOp)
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
        Assert.Equal(expectedFramesPerOp, responder.ReceivedFrames.Count);

        byte[][] results = await client.ReadIndividualAsync(variables);
        Assert.Equal(expectedFramesPerOp * 2, responder.ReceivedFrames.Count);
        Assert.Equal(blockCount, results.Length);
        for (int i = 0; i < blockCount; i++)
        {
            Assert.Equal(items[i].Data.ToArray(), results[i]);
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
            Assert.Equal([0x1234, 0xABCD], await client.ReadWordsAsync("%MW50", 2));
            Assert.True(dribble.InboundChunksEmitted > 4);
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
            Assert.True(coalesce.CoalescedFlushes >= 2);
            Assert.Equal([11, 22], readResults[0]);
            Assert.Equal([33, 44], readResults[1]);
        }

        var tcpReset = HalfOpenBlackholeFaultPlan.TcpResetAfterFrames(frames: 0, midFrameBytes: 8);
        await using (var ctx = new FaultInjectionConnectionContext(tcpReset))
        await using (var responder = new MockXgtFaultResponder(ctx))
        await using (var session = new KableSession<XgtFrame>(new FaultInjectionConnectionFactory(ctx), new XgtCodec()))
        await using (var client = new XgtClient(session, new XgtOptions { Timeout = TimeSpan.FromSeconds(2) }))
        {
            await client.ConnectAsync();
            await Assert.ThrowsAsync<DeviceDisconnectedException>(() => client.ReadWordsAsync("%MW0", 1));
            Assert.True(tcpReset.ResetInjected);
        }

        var lateReply = new LateReplyFaultPlan(TimeSpan.FromMilliseconds(250), deliverAfterDelay: true, triggerOnWrite: 1);
        await using (var ctx = new FaultInjectionConnectionContext(lateReply))
        await using (var responder = new MockXgtFaultResponder(ctx))
        await using (var session = new KableSession<XgtFrame>(new FaultInjectionConnectionFactory(ctx), new XgtCodec()))
        await using (var client = new XgtClient(session, new XgtOptions { Timeout = TimeSpan.FromMilliseconds(60) }))
        {
            await client.ConnectAsync();
            await Assert.ThrowsAsync<DeviceTimeoutException>(() => client.ReadWordsAsync("%MW0", 1));
            client.DefaultTimeout = TimeSpan.FromSeconds(2);
            await client.WriteWordsAsync("%MW1", new ushort[] { 77 });
            Assert.Equal([77], await client.ReadWordsAsync("%MW1", 1));
        }
    }

    [Fact]
    public async Task XgtPlcTagAccessor_ImplementsNonThrowingContract()
    {
        await using var ctx = new FaultInjectionConnectionContext();
        await using var responder = new MockXgtFaultResponder(ctx);
        responder.InjectError("%MB1998", errorStatus: 0xFFFF, errorCode: 0x0011);
        responder.InjectError("%MW999", errorStatus: 0xFFFF, errorCode: 0x0022);
        await using var session = new KableSession<XgtFrame>(new FaultInjectionConnectionFactory(ctx), new XgtCodec());
        await using var client = new XgtClient(session, new XgtOptions());
        await client.ConnectAsync();

        IPlcTagAccessor accessor = new XgtPlcTagAccessor(client);
        Assert.True((await accessor.TryWriteAsync("%MW10", 0x12345678)).IsSuccess);
        PlcReadResult<int> readInt = await accessor.TryReadAsync<int>("%MW10");
        Assert.True(readInt.IsSuccess);
        Assert.Equal(0x12345678, readInt.Value);

        Assert.True((await accessor.TryWriteAsync("%MX20", true)).IsSuccess);
        Assert.True((await accessor.TryReadAsync<bool>("%MX20")).Value);

        PlcReadResult<byte[]> bytes = await accessor.TryReadBytesAsync("%MW10", 4);
        Assert.True(bytes.IsSuccess);
        Assert.Equal([0x78, 0x56, 0x34, 0x12], bytes.Value);

        PlcReadResult<ushort> err = await accessor.TryReadAsync<ushort>("%MW999");
        Assert.False(err.IsSuccess);
        Assert.Equal("0x0011", err.ErrorCode);
    }
}
