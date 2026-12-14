namespace Kable.S7.Tests;

using System;
using System.Buffers;
using Common.Testing.Traits;
using Kable.Exceptions;
using Kable.S7.Codecs;
using Kable.S7.Protocol;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class S7CodecTests
{
    [Fact]
    public void CodecProperties_DefaultInstance_UsesFifoModeWithoutCorrelationId()
    {
        var codec = new S7Codec();
        var frame = S7PduBuilder.BuildCotpConnectionRequest(0x0100, 0x0102);

        codec.SupportsCorrelationId.ShouldBeFalse();
        codec.ExtractCorrelationId(frame).ShouldBeNull();
        codec.IsAutonomousMessage(frame).ShouldBeFalse();
    }

    [Fact]
    public void EncodeAndDecode_CotpAndS7Frames_RoundTripsCleanly()
    {
        var codec = new S7Codec();
        var writer = new ArrayBufferWriter<byte>();

        var cr = S7PduBuilder.BuildCotpConnectionRequest(0x0100, 0x0102);
        codec.Encode(cr, writer);

        var seq = new ReadOnlySequence<byte>(writer.WrittenMemory);
        seq.Length.ShouldBe(22);
        codec.TryDecode(ref seq, out var decodedCr).ShouldBeTrue();
        seq.Length.ShouldBe(0);
        decodedCr.CotpPduType.ShouldBe(S7ProtocolConstants.CotpConnectionRequest);
        decodedCr.CotpBody.Length.ShouldBe(16);
        decodedCr.S7Pdu.IsEmpty.ShouldBeTrue();

        writer.Clear();
        var setup = S7PduBuilder.BuildSetupCommRequest(pduReference: 7, pduSize: 960);
        codec.Encode(setup, writer);

        var setupSeq = new ReadOnlySequence<byte>(writer.WrittenMemory);
        codec.TryDecode(ref setupSeq, out var decodedSetup).ShouldBeTrue();
        setupSeq.Length.ShouldBe(0);
        decodedSetup.IsCotpData.ShouldBeTrue();
        decodedSetup.S7Pdu.ToArray().ShouldBe(setup.S7Pdu.ToArray());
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
        codec.TryDecode(ref partialHeader, out _).ShouldBeFalse();
        partialHeader.Length.ShouldBe(2);

        // Full TPKT header but partial payload
        var partialPayload = new ReadOnlySequence<byte>(full.AsMemory(0, 10));
        codec.TryDecode(ref partialPayload, out _).ShouldBeFalse();
        partialPayload.Length.ShouldBe(10);

        // Multi-segment ReadOnlySequence
        var seg1 = new TestSegment(full.AsMemory(0, 7));
        var seg2 = seg1.Append(full.AsMemory(7));
        var multiSeg = new ReadOnlySequence<byte>(seg1, 0, seg2, seg2.Memory.Length);
        codec.TryDecode(ref multiSeg, out var decoded).ShouldBeTrue();
        multiSeg.Length.ShouldBe(0);
        decoded.S7Pdu.ToArray().ShouldBe(readReq.S7Pdu.ToArray());
    }

    [Fact]
    public void EncodeAndDecode_MaxFrameSizeAndTpktGuards_ThrowExpectedExceptions()
    {
        var smallCodec = new S7Codec(maxFrameSize: 16);
        var writer = new ArrayBufferWriter<byte>();
        var cr = S7PduBuilder.BuildCotpConnectionRequest(0x0100, 0x0101);

        Should.Throw<ArgumentOutOfRangeException>(() => smallCodec.Encode(cr, writer));

        var wireCodec = new S7Codec();
        wireCodec.Encode(cr, writer);
        var oversizedSeq = new ReadOnlySequence<byte>(writer.WrittenMemory);
        Should.Throw<ProtocolViolationException>(() => smallCodec.TryDecode(ref oversizedSeq, out _));

        // Corrupt TPKT version byte
        byte[] badTpkt = [0x04, 0x00, 0x00, 0x07, 0x02, 0xF0, 0x80];
        var badSeq = new ReadOnlySequence<byte>(badTpkt);
        Should.Throw<ProtocolViolationException>(() => wireCodec.TryDecode(ref badSeq, out _));
    }

    [Theory]
    [InlineData(0, 2, S7ConnectionType.Pg, (ushort)0x0102)]
    [InlineData(0, 1, S7ConnectionType.Pg, (ushort)0x0101)]
    [InlineData(1, 2, S7ConnectionType.Op, (ushort)0x0222)]
    [InlineData(0, 0, S7ConnectionType.Basic, (ushort)0x0300)]
    public void CalculateRemoteTsap_ValidParameters_ComputesExpectedTsapForS7Families(
        int rack,
        int slot,
        S7ConnectionType connType,
        ushort expectedTsap)
    {
        S7PduBuilder.CalculateRemoteTsap(rack, slot, connType).ShouldBe(expectedTsap);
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
