namespace Kable.Melsec.Tests.Codecs;

using System;
using System.Buffers;
using System.Buffers.Binary;
using Common.Testing.Traits;
using Kable.Melsec.Codecs;
using Kable.Melsec.Protocol;
using Shouldly;
using Xunit;

/// <summary>
/// Dual-role SLMP 3E framing: slaves decode 0x0050 requests and encode 0x00D0
/// responses; masters keep encoding requests and decoding EndCode bodies.
/// </summary>
[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class MelsecSlmpCodecDualRoleTests
{
    [Fact]
    public void TryDecode_EncodedReadRequest_ExposesCommandSubcommandAndDeviceData()
    {
        var codec = new MelsecSlmpCodec();
        var writer = new ArrayBufferWriter<byte>();
        var request = Slmp3EFrame.CreateReadDeviceRequest(
            device: MelsecDeviceCode.D,
            headDeviceNo: 1000,
            devicePoints: 2);

        codec.Encode(request, writer);

        var seq = new ReadOnlySequence<byte>(writer.WrittenMemory);
        codec.TryDecode(ref seq, out var decoded).ShouldBeTrue();
        seq.Length.ShouldBe(0);

        decoded.IsRequest.ShouldBeTrue();
        decoded.IsResponse.ShouldBeFalse();
        decoded.Subheader.ShouldBe((ushort)0x0050);
        decoded.Command.ShouldBe((ushort)0x0401);
        decoded.Subcommand.ShouldBe((ushort)0x0000);
        decoded.MonitoringTimer.ShouldBe((ushort)16);
        decoded.EndCode.ShouldBe((ushort)0);

        decoded.Data.Length.ShouldBe(6);
        int headNo = decoded.Data.Span[0] | (decoded.Data.Span[1] << 8) | (decoded.Data.Span[2] << 16);
        headNo.ShouldBe(1000);
        decoded.Data.Span[3].ShouldBe((byte)MelsecDeviceCode.D);
        BinaryPrimitives.ReadUInt16LittleEndian(decoded.Data.Span.Slice(4, 2)).ShouldBe((ushort)2);
    }

    [Fact]
    public void TryDecode_EncodedWriteRequest_ExposesWritePayload()
    {
        var codec = new MelsecSlmpCodec();
        var writer = new ArrayBufferWriter<byte>();
        ushort[] values = [0x1111, 0x2222];
        var request = Slmp3EFrame.CreateWriteWordsRequest(
            device: MelsecDeviceCode.W,
            headDeviceNo: 50,
            values: values);

        codec.Encode(request, writer);

        var seq = new ReadOnlySequence<byte>(writer.WrittenMemory);
        codec.TryDecode(ref seq, out var decoded).ShouldBeTrue();

        decoded.Subheader.ShouldBe((ushort)0x0050);
        decoded.Command.ShouldBe((ushort)0x1401);
        decoded.Subcommand.ShouldBe((ushort)0x0000);
        decoded.Data.Length.ShouldBe(10);
        decoded.Data.Span[3].ShouldBe((byte)MelsecDeviceCode.W);
        BinaryPrimitives.ReadUInt16LittleEndian(decoded.Data.Span.Slice(6, 2)).ShouldBe((ushort)0x1111);
        BinaryPrimitives.ReadUInt16LittleEndian(decoded.Data.Span.Slice(8, 2)).ShouldBe((ushort)0x2222);
    }

    [Fact]
    public void Encode_CreateResponse_WritesD0SubheaderAndEndCodeBody()
    {
        var codec = new MelsecSlmpCodec();
        var writer = new ArrayBufferWriter<byte>();
        byte[] payload = new byte[4];
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(0, 2), 1234);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(2, 2), 5678);

        var response = Slmp3EFrame.CreateResponse(endCode: 0, data: payload);
        codec.Encode(response, writer);

        ReadOnlySpan<byte> span = writer.WrittenSpan;
        span.Length.ShouldBe(15);
        span[0].ShouldBe((byte)0xD0);
        span[1].ShouldBe((byte)0x00);
        span[2].ShouldBe((byte)0x00);
        span[3].ShouldBe((byte)0xFF);
        BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(4, 2)).ShouldBe((ushort)0x03FF);
        BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(7, 2)).ShouldBe((ushort)6);
        BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(9, 2)).ShouldBe((ushort)0);
        BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(11, 2)).ShouldBe((ushort)1234);
        BinaryPrimitives.ReadUInt16LittleEndian(span.Slice(13, 2)).ShouldBe((ushort)5678);
    }

    [Fact]
    public void EncodeThenTryDecode_ErrorResponse_PreservesEndCode()
    {
        var codec = new MelsecSlmpCodec();
        var writer = new ArrayBufferWriter<byte>();
        var response = Slmp3EFrame.CreateResponse(endCode: 0xC050, data: ReadOnlyMemory<byte>.Empty);

        codec.Encode(response, writer);

        var seq = new ReadOnlySequence<byte>(writer.WrittenMemory);
        codec.TryDecode(ref seq, out var decoded).ShouldBeTrue();
        seq.Length.ShouldBe(0);
        decoded.IsResponse.ShouldBeTrue();
        decoded.IsRequest.ShouldBeFalse();
        decoded.Subheader.ShouldBe((ushort)0x00D0);
        decoded.EndCode.ShouldBe((ushort)0xC050);
        decoded.IsSuccess.ShouldBeFalse();
        decoded.Command.ShouldBe((ushort)0);
        decoded.Data.IsEmpty.ShouldBeTrue();
    }

    [Fact]
    public void EncodeThenTryDecode_SuccessResponse_RoundTripsData()
    {
        var codec = new MelsecSlmpCodec();
        var writer = new ArrayBufferWriter<byte>();
        byte[] payload = new byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(payload, 0x1234);
        var response = Slmp3EFrame.CreateResponse(
            endCode: 0,
            data: payload,
            networkNo: 1,
            pcNo: 2,
            destModuleIo: 0x03FF,
            destModuleStation: 3);

        codec.Encode(response, writer);

        var seq = new ReadOnlySequence<byte>(writer.WrittenMemory);
        codec.TryDecode(ref seq, out var decoded).ShouldBeTrue();
        decoded.Subheader.ShouldBe((ushort)0x00D0);
        decoded.NetworkNo.ShouldBe((byte)1);
        decoded.PcNo.ShouldBe((byte)2);
        decoded.DestModuleStation.ShouldBe((byte)3);
        decoded.EndCode.ShouldBe((ushort)0);
        decoded.IsSuccess.ShouldBeTrue();
        BinaryPrimitives.ReadUInt16LittleEndian(decoded.Data.Span).ShouldBe((ushort)0x1234);
    }

    [Fact]
    public void TryDecode_IncompleteRequest_WaitsWithoutConsuming()
    {
        var codec = new MelsecSlmpCodec();
        var writer = new ArrayBufferWriter<byte>();
        codec.Encode(Slmp3EFrame.CreateReadDeviceRequest(MelsecDeviceCode.D, 0, 1), writer);

        byte[] truncated = writer.WrittenSpan.Slice(0, 12).ToArray();
        var seq = new ReadOnlySequence<byte>(truncated);
        bool decoded = codec.TryDecode(ref seq, out var frame);

        decoded.ShouldBeFalse();
        frame.ShouldBeNull();
        seq.Length.ShouldBe(12);
    }

    [Fact]
    public void TryDecode_RequestDataLengthBelowCommandHeader_DropsOneByte()
    {
        var codec = new MelsecSlmpCodec();
        byte[] raw = new byte[20];
        raw[0] = 0x50;
        raw[1] = 0x00;
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(7, 2), 4); // < MonitoringTimer+Command+Subcommand (6)

        var seq = new ReadOnlySequence<byte>(raw);
        bool decoded = codec.TryDecode(ref seq, out var frame);

        decoded.ShouldBeFalse();
        frame.ShouldBeNull();
        seq.Length.ShouldBe(19);
    }
}
