namespace Kable.Xgt.Tests.Codecs;

using System;
using System.Buffers;
using Kable.Exceptions;
using Kable.Xgt.Codecs;
using Kable.Xgt.Protocol;
using Xunit;

public sealed class XgtCodecTests
{
    [Fact]
    public void EncodeAndDecode_RoundTripsHeaderPayloadAndBcc()
    {
        var codec = new XgtCodec();
        var writer = new ArrayBufferWriter<byte>();
        byte[] payload = XgtInstructionBuilder.BuildReadContinuousRequest("%MW100", 4);
        var frame = XgtFrame.CreateClientFrame(invokeId: 0x002A, payload, XgtCpuInfo.Xgi, plcInfo: 0x0102, feNetPosition: 0x03);

        codec.Encode(frame, writer);
        byte[] wire = writer.WrittenSpan.ToArray();

        Assert.Equal(XgtProtocolConstants.HeaderSize + payload.Length, wire.Length);
        Assert.Equal(XgtHeader.ComputeBcc(wire.AsSpan(0, 19)), wire[19]);
        Assert.True(codec.SupportsCorrelationId);
        Assert.Equal("002A", codec.ExtractCorrelationId(frame));

        var seq = new ReadOnlySequence<byte>(wire);
        Assert.True(codec.TryDecode(ref seq, out XgtFrame decoded));
        Assert.Equal(0, seq.Length);
        Assert.Equal((ushort)0x002A, decoded.InvokeId);
        Assert.Equal(XgtCpuInfo.Xgi, decoded.Header.CpuInfo);
        Assert.Equal((ushort)0x0102, decoded.Header.PlcInfo);
        Assert.Equal((byte)0x03, decoded.Header.FEnetPosition);
        Assert.Equal(payload, decoded.Payload.ToArray());
        Assert.False(codec.IsAutonomousMessage(decoded));
    }

    [Fact]
    public void TryDecode_FragmentedAndCoalescedFrames_HandlesPartialReadsWithoutConsuming()
    {
        var codec = new XgtCodec();
        var writer = new ArrayBufferWriter<byte>();
        var frame1 = XgtFrame.CreateClientFrame(0x0001, new byte[] { 0x54, 0x00, 0x02, 0x00 });
        var frame2 = XgtFrame.CreateClientFrame(0xABCD, new byte[] { 0x58, 0x00, 0x14, 0x00, 0xAA });

        codec.Encode(frame1, writer);
        int firstLen = writer.WrittenCount;
        codec.Encode(frame2, writer);
        byte[] combined = writer.WrittenSpan.ToArray();

        var partialHeader = new ReadOnlySequence<byte>(combined.AsMemory(0, 12));
        Assert.False(codec.TryDecode(ref partialHeader, out _));
        Assert.Equal(12, partialHeader.Length);

        var partialPayload = new ReadOnlySequence<byte>(combined.AsMemory(0, firstLen - 1));
        Assert.False(codec.TryDecode(ref partialPayload, out _));
        Assert.Equal(firstLen - 1, partialPayload.Length);

        var coalesced = new ReadOnlySequence<byte>(combined);
        Assert.True(codec.TryDecode(ref coalesced, out XgtFrame decoded1));
        Assert.Equal("0001", codec.ExtractCorrelationId(decoded1));

        Assert.True(codec.TryDecode(ref coalesced, out XgtFrame decoded2));
        Assert.Equal("ABCD", codec.ExtractCorrelationId(decoded2));
        Assert.Equal(0, coalesced.Length);
    }

    [Fact]
    public void TryDecode_BadCompanyId_ThrowsProtocolViolationException()
    {
        var codec = new XgtCodec();
        var writer = new ArrayBufferWriter<byte>();
        codec.Encode(XgtFrame.CreateClientFrame(1, new byte[] { 0x01, 0x02 }), writer);

        byte[] corrupted = writer.WrittenSpan.ToArray();
        corrupted[0] = (byte)'X';
        corrupted[19] = XgtHeader.ComputeBcc(corrupted.AsSpan(0, 19));

        var seq = new ReadOnlySequence<byte>(corrupted);
        Assert.Throws<ProtocolViolationException>(() => codec.TryDecode(ref seq, out _));
    }

    [Fact]
    public void TryDecode_BadBcc_ThrowsProtocolViolationException()
    {
        var codec = new XgtCodec();
        var writer = new ArrayBufferWriter<byte>();
        codec.Encode(XgtFrame.CreateClientFrame(7, new byte[] { 0x10, 0x20, 0x30 }), writer);

        byte[] corrupted = writer.WrittenSpan.ToArray();
        corrupted[19] ^= 0xFF;

        var seq = new ReadOnlySequence<byte>(corrupted);
        Assert.Throws<ProtocolViolationException>(() => codec.TryDecode(ref seq, out _));
    }

    [Fact]
    public void EncodeAndDecode_ExceedingMaxFrameSize_ThrowsExpectedExceptions()
    {
        var limitedCodec = new XgtCodec(maxFrameSize: 32);
        var wireCodec = new XgtCodec();
        var oversized = XgtFrame.CreateClientFrame(9, new byte[40]);
        var writer = new ArrayBufferWriter<byte>();

        Assert.Throws<ArgumentOutOfRangeException>(() => limitedCodec.Encode(oversized, writer));

        wireCodec.Encode(oversized, writer);
        var seq = new ReadOnlySequence<byte>(writer.WrittenMemory);
        Assert.Throws<ProtocolViolationException>(() => limitedCodec.TryDecode(ref seq, out _));
    }

    [Fact]
    public void TryExtractCorrelationKey_ReturnsInvokeIdWithoutAllocating()
    {
        var codec = new XgtCodec();
        var frame = XgtFrame.CreateClientFrame(invokeId: 0xABCD, new byte[] { 0x01 });

        Assert.IsAssignableFrom<Kable.Codecs.INumericCorrelationCodec<XgtFrame>>(codec);
        Assert.True(codec.TryExtractCorrelationKey(frame, out ulong key));
        Assert.Equal(0xABCDUL, key);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            Assert.True(codec.TryExtractCorrelationKey(frame, out _));
        }
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }
}
