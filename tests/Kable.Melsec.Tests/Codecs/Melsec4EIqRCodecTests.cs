namespace Kable.Melsec.Tests.Codecs;

using System;
using System.Buffers;
using System.Buffers.Binary;
using Common.Testing.Traits;
using Kable.Codecs;
using Kable.Melsec;
using Kable.Melsec.Codecs;
using Kable.Melsec.Protocol;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class Melsec4EIqRCodecTests
{
    [Fact]
    public void Frame4E_RequestAndResponse_RoundTripSerialNoAndReserved()
    {
        var codec = new MelsecSlmpCodec(frameType: MelsecFrameType.Frame4E);
        codec.SupportsCorrelationId.ShouldBeTrue();
        codec.ShouldBeAssignableTo<INumericCorrelationCodec<Slmp3EFrame>>();

        var req = Slmp3EFrame.CreateReadDeviceRequest(
            device: MelsecDeviceCode.D,
            headDeviceNo: 100,
            devicePoints: 4,
            frameType: MelsecFrameType.Frame4E,
            serialNo: 0x1234);

        var writer = new ArrayBufferWriter<byte>();
        codec.Encode(req, writer);
        ReadOnlySpan<byte> wire = writer.WrittenSpan;

        wire[0].ShouldBe((byte)0x54);
        wire[1].ShouldBe((byte)0x00);
        BinaryPrimitives.ReadUInt16LittleEndian(wire.Slice(2, 2)).ShouldBe((ushort)0x1234);
        BinaryPrimitives.ReadUInt16LittleEndian(wire.Slice(4, 2)).ShouldBe((ushort)0x0000);
        wire.Length.ShouldBe(25);

        var seq = new ReadOnlySequence<byte>(writer.WrittenMemory);
        codec.TryDecode(ref seq, out var decodedReq).ShouldBeTrue();
        seq.Length.ShouldBe(0);
        decodedReq.IsRequest.ShouldBeTrue();
        decodedReq.Is4E.ShouldBeTrue();
        decodedReq.SerialNo.ShouldBe((ushort)0x1234);
        codec.TryExtractCorrelationKey(decodedReq, out ulong reqKey).ShouldBeTrue();
        reqKey.ShouldBe(0x1234UL);

        var rsp = Slmp3EFrame.CreateResponse(
            endCode: 0,
            data: new byte[] { 0x11, 0x22 },
            frameType: MelsecFrameType.Frame4E,
            serialNo: 0x1234);

        writer.Clear();
        codec.Encode(rsp, writer);
        writer.WrittenSpan[0].ShouldBe((byte)0xD4);
        writer.WrittenSpan[1].ShouldBe((byte)0x00);
        BinaryPrimitives.ReadUInt16LittleEndian(writer.WrittenSpan.Slice(2, 2)).ShouldBe((ushort)0x1234);

        var rspSeq = new ReadOnlySequence<byte>(writer.WrittenMemory);
        codec.TryDecode(ref rspSeq, out var decodedRsp).ShouldBeTrue();
        decodedRsp.IsResponse.ShouldBeTrue();
        decodedRsp.IsSuccess.ShouldBeTrue();
        decodedRsp.SerialNo.ShouldBe((ushort)0x1234);
        codec.TryExtractCorrelationKey(decodedRsp, out ulong rspKey).ShouldBeTrue();
        rspKey.ShouldBe(0x1234UL);
    }

    [Fact]
    public void Codec3E_TryExtractCorrelationKey_ReturnsFalseToPreserveFifo()
    {
        var codec3E = new MelsecSlmpCodec(frameType: MelsecFrameType.Frame3E);
        var frame3E = Slmp3EFrame.CreateReadDeviceRequest(MelsecDeviceCode.D, 0, 1);

        codec3E.SupportsCorrelationId.ShouldBeFalse();
        codec3E.TryExtractCorrelationKey(frame3E, out _).ShouldBeFalse();

        var codec4E = new MelsecSlmpCodec(frameType: MelsecFrameType.Frame4E);
        codec4E.TryExtractCorrelationKey(frame3E, out _).ShouldBeFalse();
    }

    [Fact]
    public void IqR_RequestFrames_Encode4ByteDeviceNoAnd2ByteDeviceCode()
    {
        var wordRead = Slmp3EFrame.CreateReadDeviceRequest(
            device: MelsecDeviceCode.D,
            headDeviceNo: 0x01020304,
            devicePoints: 10,
            isBitAccess: false,
            series: MelsecSeries.IqR);

        wordRead.Command.ShouldBe((ushort)0x0401);
        wordRead.Subcommand.ShouldBe((ushort)0x0002);
        wordRead.Data.Length.ShouldBe(8);
        BinaryPrimitives.ReadInt32LittleEndian(wordRead.Data.Span.Slice(0, 4)).ShouldBe(0x01020304);
        BinaryPrimitives.ReadUInt16LittleEndian(wordRead.Data.Span.Slice(4, 2)).ShouldBe((ushort)MelsecDeviceCode.D);
        BinaryPrimitives.ReadUInt16LittleEndian(wordRead.Data.Span.Slice(6, 2)).ShouldBe((ushort)10);

        var bitRead = Slmp3EFrame.CreateReadDeviceRequest(
            device: MelsecDeviceCode.M,
            headDeviceNo: 50000,
            devicePoints: 16,
            isBitAccess: true,
            series: MelsecSeries.IqR);

        bitRead.Command.ShouldBe((ushort)0x0401);
        bitRead.Subcommand.ShouldBe((ushort)0x0003);
        bitRead.Data.Length.ShouldBe(8);
    }

    [Theory]
    [InlineData(new[] { true, false }, new byte[] { 0x10 })]
    [InlineData(new[] { false, true }, new byte[] { 0x01 })]
    [InlineData(new[] { true, true }, new byte[] { 0x11 })]
    [InlineData(new[] { true, false, true }, new byte[] { 0x10, 0x10 })]
    [InlineData(new[] { false, true, false, true, true }, new byte[] { 0x01, 0x01, 0x10 })]
    public void BitBatchWrite_OddAndEvenCounts_Packs4BitNibblesCorrectly(bool[] bits, byte[] expectedPacked)
    {
        var reqQnA = Slmp3EFrame.CreateWriteBitsRequest(
            device: MelsecDeviceCode.M,
            headDeviceNo: 100,
            values: bits,
            series: MelsecSeries.QnA_L);

        reqQnA.Command.ShouldBe((ushort)0x1401);
        reqQnA.Subcommand.ShouldBe((ushort)0x0001);
        BinaryPrimitives.ReadUInt16LittleEndian(reqQnA.Data.Span.Slice(4, 2)).ShouldBe((ushort)bits.Length);
        reqQnA.Data.Span.Slice(6).ToArray().ShouldBe(expectedPacked);

        var reqIqR = Slmp3EFrame.CreateWriteBitsRequest(
            device: MelsecDeviceCode.X,
            headDeviceNo: 0x1A0,
            values: bits,
            series: MelsecSeries.IqR);

        reqIqR.Command.ShouldBe((ushort)0x1401);
        reqIqR.Subcommand.ShouldBe((ushort)0x0003);
        reqIqR.Data.Span.Slice(8).ToArray().ShouldBe(expectedPacked);
    }
}
