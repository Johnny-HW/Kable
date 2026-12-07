namespace Kable.S7.Tests;

using System;
using System.Buffers;
using Kable.Exceptions;
using Kable.S7.Codecs;
using Kable.S7.Protocol;
using Xunit;

public sealed class S7CodecTests
{
    [Fact]
    public void CodecProperties_UseFifoModeWithoutCorrelationId()
    {
        var codec = new S7Codec();
        var frame = S7PduBuilder.BuildCotpConnectionRequest(0x0100, 0x0102);

        Assert.False(codec.SupportsCorrelationId);
        Assert.Null(codec.ExtractCorrelationId(frame));
        Assert.False(codec.IsAutonomousMessage(frame));
    }

    [Fact]
    public void EncodeAndDecode_RoundTripsCotpConnectAndS7DataFrames()
    {
        var codec = new S7Codec();
        var writer = new ArrayBufferWriter<byte>();

        var cr = S7PduBuilder.BuildCotpConnectionRequest(0x0100, 0x0102);
        codec.Encode(cr, writer);

        var seq = new ReadOnlySequence<byte>(writer.WrittenMemory);
        Assert.Equal(22, seq.Length);
        Assert.True(codec.TryDecode(ref seq, out var decodedCr));
        Assert.Equal(0, seq.Length);
        Assert.Equal(S7ProtocolConstants.CotpConnectionRequest, decodedCr.CotpPduType);
        Assert.Equal(16, decodedCr.CotpBody.Length);
        Assert.True(decodedCr.S7Pdu.IsEmpty);

        writer.Clear();
        var setup = S7PduBuilder.BuildSetupCommRequest(pduReference: 7, pduSize: 960);
        codec.Encode(setup, writer);

        var setupSeq = new ReadOnlySequence<byte>(writer.WrittenMemory);
        Assert.True(codec.TryDecode(ref setupSeq, out var decodedSetup));
        Assert.Equal(0, setupSeq.Length);
        Assert.True(decodedSetup.IsCotpData);
        Assert.Equal(setup.S7Pdu.ToArray(), decodedSetup.S7Pdu.ToArray());
    }

    [Fact]
    public void TryDecode_PartialFramesAndMultiSegmentSequence_DecodesCleanly()
    {
        var codec = new S7Codec();
        var writer = new ArrayBufferWriter<byte>();
        var readReq = S7PduBuilder.BuildReadVarRequest(
            pduReference: 1,
            S7Area.DataBlock,
            dbNumber: 1,
            byteOffset: 0,
            bitOffset: 0,
            S7TransportSize.Byte,
            count: 4);
        codec.Encode(readReq, writer);
        byte[] full = writer.WrittenSpan.ToArray();

        // Partial TPKT header (< 4 bytes)
        var partialHeader = new ReadOnlySequence<byte>(full.AsMemory(0, 2));
        Assert.False(codec.TryDecode(ref partialHeader, out _));
        Assert.Equal(2, partialHeader.Length);

        // Full TPKT header but partial payload
        var partialPayload = new ReadOnlySequence<byte>(full.AsMemory(0, 10));
        Assert.False(codec.TryDecode(ref partialPayload, out _));
        Assert.Equal(10, partialPayload.Length);

        // Multi-segment ReadOnlySequence
        var seg1 = new TestSegment(full.AsMemory(0, 7));
        var seg2 = seg1.Append(full.AsMemory(7));
        var multiSeg = new ReadOnlySequence<byte>(seg1, 0, seg2, seg2.Memory.Length);
        Assert.True(codec.TryDecode(ref multiSeg, out var decoded));
        Assert.Equal(0, multiSeg.Length);
        Assert.Equal(readReq.S7Pdu.ToArray(), decoded.S7Pdu.ToArray());
    }

    [Fact]
    public void EncodeAndDecode_MaxFrameSizeAndTpktGuards_ThrowExpectedExceptions()
    {
        var smallCodec = new S7Codec(maxFrameSize: 16);
        var writer = new ArrayBufferWriter<byte>();
        var cr = S7PduBuilder.BuildCotpConnectionRequest(0x0100, 0x0101);

        Assert.Throws<ArgumentOutOfRangeException>(() => smallCodec.Encode(cr, writer));

        var wireCodec = new S7Codec();
        wireCodec.Encode(cr, writer);
        var oversizedSeq = new ReadOnlySequence<byte>(writer.WrittenMemory);
        Assert.Throws<ProtocolViolationException>(() => smallCodec.TryDecode(ref oversizedSeq, out _));

        // Corrupt TPKT version byte
        byte[] badTpkt = [0x04, 0x00, 0x00, 0x07, 0x02, 0xF0, 0x80];
        var badSeq = new ReadOnlySequence<byte>(badTpkt);
        Assert.Throws<ProtocolViolationException>(() => wireCodec.TryDecode(ref badSeq, out _));
    }

    [Theory]
    [InlineData(0, 2, S7ConnectionType.Pg, (ushort)0x0102)]
    [InlineData(0, 1, S7ConnectionType.Pg, (ushort)0x0101)]
    [InlineData(1, 2, S7ConnectionType.Op, (ushort)0x0222)]
    [InlineData(0, 0, S7ConnectionType.Basic, (ushort)0x0300)]
    public void CalculateRemoteTsap_ComputesExpectedTsapForS7Families(
        int rack,
        int slot,
        S7ConnectionType connType,
        ushort expectedTsap)
    {
        Assert.Equal(expectedTsap, S7PduBuilder.CalculateRemoteTsap(rack, slot, connType));
    }

    private sealed class TestSegment : ReadOnlySequenceSegment<byte>
    {
        public TestSegment(ReadOnlyMemory<byte> memory)
        {
            Memory = memory;
        }

        public TestSegment Append(ReadOnlyMemory<byte> memory)
        {
            var next = new TestSegment(memory) { RunningIndex = RunningIndex + Memory.Length };
            Next = next;
            return next;
        }
    }
}
