namespace Kable.Xgt.Tests.Codecs;

using System;
using System.Buffers;
using Common.Testing.Traits;
using Kable.Exceptions;
using Kable.Xgt.Codecs;
using Kable.Xgt.Protocol;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class XgtCodecTests
{
    [Fact]
    public void EncodeAndDecode_ClientFrame_RoundTripsHeaderPayloadAndBcc()
    {
        var codec = new XgtCodec();
        var writer = new ArrayBufferWriter<byte>();
        byte[] payload = XgtInstructionBuilder.BuildReadContinuousRequest("%MW100", 4);
        var frame = XgtFrame.CreateClientFrame(invokeId: 0x002A, payload, XgtCpuInfo.Xgi, plcInfo: 0x0102, feNetPosition: 0x03);

        codec.Encode(frame, writer);
        byte[] wire = writer.WrittenSpan.ToArray();

        wire.Length.ShouldBe(XgtProtocolConstants.HeaderSize + payload.Length);
        wire[19].ShouldBe(XgtHeader.ComputeBcc(wire.AsSpan(0, 19)));
        codec.SupportsCorrelationId.ShouldBeTrue();
        codec.ExtractCorrelationId(frame).ShouldBe("002A");

        var seq = new ReadOnlySequence<byte>(wire);
        codec.TryDecode(ref seq, out XgtFrame decoded).ShouldBeTrue();
        seq.Length.ShouldBe(0);
        decoded.InvokeId.ShouldBe((ushort)0x002A);
        decoded.Header.CpuInfo.ShouldBe(XgtCpuInfo.Xgi);
        decoded.Header.PlcInfo.ShouldBe((ushort)0x0102);
        decoded.Header.FEnetPosition.ShouldBe((byte)0x03);
        decoded.Payload.ToArray().ShouldBe(payload);
        codec.IsAutonomousMessage(decoded).ShouldBeFalse();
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
        codec.TryDecode(ref partialHeader, out _).ShouldBeFalse();
        partialHeader.Length.ShouldBe(12);

        var partialPayload = new ReadOnlySequence<byte>(combined.AsMemory(0, firstLen - 1));
        codec.TryDecode(ref partialPayload, out _).ShouldBeFalse();
        partialPayload.Length.ShouldBe(firstLen - 1);

        var coalesced = new ReadOnlySequence<byte>(combined);
        codec.TryDecode(ref coalesced, out XgtFrame decoded1).ShouldBeTrue();
        codec.ExtractCorrelationId(decoded1).ShouldBe("0001");

        codec.TryDecode(ref coalesced, out XgtFrame decoded2).ShouldBeTrue();
        codec.ExtractCorrelationId(decoded2).ShouldBe("ABCD");
        coalesced.Length.ShouldBe(0);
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
        Should.Throw<ProtocolViolationException>(() => codec.TryDecode(ref seq, out _));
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
        Should.Throw<ProtocolViolationException>(() => codec.TryDecode(ref seq, out _));
    }

    [Fact]
    public void EncodeAndDecode_ExceedingMaxFrameSize_ThrowsExpectedExceptions()
    {
        var limitedCodec = new XgtCodec(maxFrameSize: 32);
        var wireCodec = new XgtCodec();
        var oversized = XgtFrame.CreateClientFrame(9, new byte[40]);
        var writer = new ArrayBufferWriter<byte>();

        Should.Throw<ArgumentOutOfRangeException>(() => limitedCodec.Encode(oversized, writer));

        wireCodec.Encode(oversized, writer);
        var seq = new ReadOnlySequence<byte>(writer.WrittenMemory);
        Should.Throw<ProtocolViolationException>(() => limitedCodec.TryDecode(ref seq, out _));
    }

    [Fact]
    public void TryExtractCorrelationKey_ValidFrame_ReturnsInvokeIdWithoutAllocating()
    {
        var codec = new XgtCodec();
        var frame = XgtFrame.CreateClientFrame(invokeId: 0xABCD, new byte[] { 0x01 });

        codec.ShouldBeAssignableTo<Kable.Codecs.INumericCorrelationCodec<XgtFrame>>();
        codec.TryExtractCorrelationKey(frame, out ulong key).ShouldBeTrue();
        key.ShouldBe(0xABCDUL);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            codec.TryExtractCorrelationKey(frame, out _).ShouldBeTrue();
        }
        (GC.GetAllocatedBytesForCurrentThread() - before).ShouldBe(0);
    }
}
