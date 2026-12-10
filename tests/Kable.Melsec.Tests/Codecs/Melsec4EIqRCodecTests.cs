namespace Kable.Melsec.Tests.Codecs;

using System;
using System.Buffers;
using System.Buffers.Binary;
using Kable.Codecs;
using Kable.Melsec;
using Kable.Melsec.Codecs;
using Kable.Melsec.Protocol;
using Xunit;

public sealed class Melsec4EIqRCodecTests
{
    [Fact]
    public void Frame4E_RequestAndResponse_RoundTripSerialNoAndReserved()
    {
        var codec = new MelsecSlmpCodec(frameType: MelsecFrameType.Frame4E);
        Assert.True(codec.SupportsCorrelationId);
        Assert.IsAssignableFrom<INumericCorrelationCodec<Slmp3EFrame>>(codec);

        var req = Slmp3EFrame.CreateReadDeviceRequest(
            device: MelsecDeviceCode.D,
            headDeviceNo: 100,
            devicePoints: 4,
            frameType: MelsecFrameType.Frame4E,
            serialNo: 0x1234);

        var writer = new ArrayBufferWriter<byte>();
        codec.Encode(req, writer);
        ReadOnlySpan<byte> wire = writer.WrittenSpan;

        Assert.Equal(0x54, wire[0]);
        Assert.Equal(0x00, wire[1]);
        Assert.Equal((ushort)0x1234, BinaryPrimitives.ReadUInt16LittleEndian(wire.Slice(2, 2)));
        Assert.Equal((ushort)0x0000, BinaryPrimitives.ReadUInt16LittleEndian(wire.Slice(4, 2)));
        Assert.Equal(25, wire.Length);

        var seq = new ReadOnlySequence<byte>(writer.WrittenMemory);
        Assert.True(codec.TryDecode(ref seq, out var decodedReq));
        Assert.Equal(0, seq.Length);
        Assert.True(decodedReq.IsRequest);
        Assert.True(decodedReq.Is4E);
        Assert.Equal((ushort)0x1234, decodedReq.SerialNo);
        Assert.True(codec.TryExtractCorrelationKey(decodedReq, out ulong reqKey));
        Assert.Equal(0x1234UL, reqKey);

        var rsp = Slmp3EFrame.CreateResponse(
            endCode: 0,
            data: new byte[] { 0x11, 0x22 },
            frameType: MelsecFrameType.Frame4E,
            serialNo: 0x1234);

        writer.Clear();
        codec.Encode(rsp, writer);
        Assert.Equal(0xD4, writer.WrittenSpan[0]);
        Assert.Equal(0x00, writer.WrittenSpan[1]);
        Assert.Equal((ushort)0x1234, BinaryPrimitives.ReadUInt16LittleEndian(writer.WrittenSpan.Slice(2, 2)));

        var rspSeq = new ReadOnlySequence<byte>(writer.WrittenMemory);
        Assert.True(codec.TryDecode(ref rspSeq, out var decodedRsp));
        Assert.True(decodedRsp.IsResponse);
        Assert.True(decodedRsp.IsSuccess);
        Assert.Equal((ushort)0x1234, decodedRsp.SerialNo);
        Assert.True(codec.TryExtractCorrelationKey(decodedRsp, out ulong rspKey));
        Assert.Equal(0x1234UL, rspKey);
    }

    [Fact]
    public void Codec3E_TryExtractCorrelationKey_ReturnsFalseToPreserveFifo()
    {
        var codec3E = new MelsecSlmpCodec(frameType: MelsecFrameType.Frame3E);
        var frame3E = Slmp3EFrame.CreateReadDeviceRequest(MelsecDeviceCode.D, 0, 1);

        Assert.False(codec3E.SupportsCorrelationId);
        Assert.False(codec3E.TryExtractCorrelationKey(frame3E, out _));

        var codec4E = new MelsecSlmpCodec(frameType: MelsecFrameType.Frame4E);
        Assert.False(codec4E.TryExtractCorrelationKey(frame3E, out _));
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

        Assert.Equal((ushort)0x0401, wordRead.Command);
        Assert.Equal((ushort)0x0002, wordRead.Subcommand);
        Assert.Equal(8, wordRead.Data.Length);
        Assert.Equal(0x01020304, BinaryPrimitives.ReadInt32LittleEndian(wordRead.Data.Span.Slice(0, 4)));
        Assert.Equal((ushort)MelsecDeviceCode.D, BinaryPrimitives.ReadUInt16LittleEndian(wordRead.Data.Span.Slice(4, 2)));
        Assert.Equal((ushort)10, BinaryPrimitives.ReadUInt16LittleEndian(wordRead.Data.Span.Slice(6, 2)));

        var bitRead = Slmp3EFrame.CreateReadDeviceRequest(
            device: MelsecDeviceCode.M,
            headDeviceNo: 50000,
            devicePoints: 16,
            isBitAccess: true,
            series: MelsecSeries.IqR);

        Assert.Equal((ushort)0x0401, bitRead.Command);
        Assert.Equal((ushort)0x0003, bitRead.Subcommand);
        Assert.Equal(8, bitRead.Data.Length);
    }

    [Theory]
    [InlineData(new[] { true, false }, new byte[] { 0x10 })]
    [InlineData(new[] { false, true }, new byte[] { 0x01 })]
    [InlineData(new[] { true, true }, new byte[] { 0x11 })]
    [InlineData(new[] { true, false, true }, new byte[] { 0x10, 0x10 })]
    [InlineData(new[] { false, true, false, true, true }, new byte[] { 0x01, 0x01, 0x10 })]
    public void BitBatchWrite_Packs4BitNibblesCorrectly(bool[] bits, byte[] expectedPacked)
    {
        var reqQnA = Slmp3EFrame.CreateWriteBitsRequest(
            device: MelsecDeviceCode.M,
            headDeviceNo: 100,
            values: bits,
            series: MelsecSeries.QnA_L);

        Assert.Equal((ushort)0x1401, reqQnA.Command);
        Assert.Equal((ushort)0x0001, reqQnA.Subcommand);
        Assert.Equal((ushort)bits.Length, BinaryPrimitives.ReadUInt16LittleEndian(reqQnA.Data.Span.Slice(4, 2)));
        Assert.Equal(expectedPacked, reqQnA.Data.Span.Slice(6).ToArray());

        var reqIqR = Slmp3EFrame.CreateWriteBitsRequest(
            device: MelsecDeviceCode.X,
            headDeviceNo: 0x1A0,
            values: bits,
            series: MelsecSeries.IqR);

        Assert.Equal((ushort)0x1401, reqIqR.Command);
        Assert.Equal((ushort)0x0003, reqIqR.Subcommand);
        Assert.Equal(expectedPacked, reqIqR.Data.Span.Slice(8).ToArray());
    }
}
