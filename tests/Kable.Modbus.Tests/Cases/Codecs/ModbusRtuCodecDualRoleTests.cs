namespace Kable.Tests.Cases.Codecs;

using System;
using System.Buffers;
using Common.Testing.Traits;
using Kable.Codecs;
using Kable.Core.Checksums;
using Shouldly;
using Xunit;

/// <summary>
/// Dual-role framing: a slave must decode 8-byte FC01-04 requests while a master
/// still decodes ByteCount-prefixed responses. CRC decides the candidate length.
/// </summary>
[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class ModbusRtuCodecDualRoleTests
{
    [Theory]
    [InlineData(0x01)]
    [InlineData(0x02)]
    [InlineData(0x03)]
    [InlineData(0x04)]
    public void TryDecode_EightByteReadRequest_ConsumesFullFrame(byte functionCode)
    {
        var codec = new ModbusRtuCodec();
        byte[] frame = CreateFrame(0x01, functionCode, 0x00, 0x10, 0x00, 0x02);

        var seq = new ReadOnlySequence<byte>(frame);
        bool success = codec.TryDecode(ref seq, out var message);

        success.ShouldBeTrue();
        message.Length.ShouldBe(8);
        message.Span[1].ShouldBe(functionCode);
        message.Span[2].ShouldBe((byte)0x00);
        message.Span[3].ShouldBe((byte)0x10);
        message.Span[4].ShouldBe((byte)0x00);
        message.Span[5].ShouldBe((byte)0x02);
        seq.Length.ShouldBe(0);
    }

    [Theory]
    [InlineData(512, new byte[] { 0x11, 0x03, 0x04, 0x00, 0x00, 0x0A }, 8, null)]
    [InlineData(256, new byte[] { 0x01, 0x03, 0xFF, 0x00, 0x00, 0x01 }, 8, null)]
    [InlineData(512, new byte[] { 0x01, 0x03, 0x04, 0x12, 0x34, 0x56, 0x78 }, 9, (byte)0x04)]
    [InlineData(512, new byte[] { 0x01, 0x02, 0x01, 0x03 }, 6, null)]
    [InlineData(512, new byte[] { 0x01, 0x10, 0x00, 0x00, 0x00, 0x02, 0x04, 0x12, 0x34, 0x56, 0x78 }, 13, (byte)0x04)]
    [InlineData(512, new byte[] { 0x01, 0x10, 0x00, 0x00, 0x00, 0x02 }, 8, null)]
    public void TryDecode_DualRoleFrames_DecodesExpectedLength(
        int maxFrameSize,
        byte[] payload,
        int expectedLength,
        byte? expectedByteCountAtIndex)
    {
        var codec = new ModbusRtuCodec(maxFrameSize: maxFrameSize);
        byte[] frame = CreateFrame(payload);

        var seq = new ReadOnlySequence<byte>(frame);
        bool success = codec.TryDecode(ref seq, out var message);

        success.ShouldBeTrue();
        message.Length.ShouldBe(expectedLength);
        message.Span[1].ShouldBe(payload[1]);
        if (expectedByteCountAtIndex is { } byteCount)
        {
            int byteCountIndex = payload[1] == 0x10 ? 6 : 2;
            message.Span[byteCountIndex].ShouldBe(byteCount);
        }
        seq.Length.ShouldBe(0);
    }

    [Theory]
    [InlineData(new byte[] { 0x01, 0x03, 0x00, 0x00, 0x00, 0x02 }, 7)]
    [InlineData(new byte[] { 0x01, 0x03, 0x04, 0x12, 0x34, 0x56, 0x78 }, 8)]
    public void TryDecode_PartialDualRoleFrame_WaitsWithoutConsuming(byte[] payload, int sliceLength)
    {
        var codec = new ModbusRtuCodec();
        byte[] frame = CreateFrame(payload);

        var seq = new ReadOnlySequence<byte>(frame.AsMemory(0, sliceLength));
        bool success = codec.TryDecode(ref seq, out var message);

        success.ShouldBeFalse();
        message.IsEmpty.ShouldBeTrue();
        seq.Length.ShouldBe(sliceLength);
    }

    [Theory]
    [InlineData(0x05)]
    [InlineData(0x06)]
    public void TryDecode_Fc05AndFc06_EightByteRequestAndResponseShareLength(byte functionCode)
    {
        var codec = new ModbusRtuCodec();
        byte[] frame = CreateFrame(0x01, functionCode, 0x00, 0x01, 0xFF, 0x00);

        var seq = new ReadOnlySequence<byte>(frame);
        codec.TryDecode(ref seq, out var message).ShouldBeTrue();
        message.Length.ShouldBe(8);
        seq.Length.ShouldBe(0);
    }

    [Fact]
    public void EncodeThenTryDecode_ReadRequest_RoundTrips()
    {
        var codec = new ModbusRtuCodec();
        byte[] pdu = [0x01, 0x03, 0x00, 0x00, 0x00, 0x0A];
        var writer = new ArrayBufferWriter<byte>();
        codec.Encode(pdu, writer);

        var seq = new ReadOnlySequence<byte>(writer.WrittenMemory);
        codec.TryDecode(ref seq, out var message).ShouldBeTrue();
        message.Length.ShouldBe(8);
        message.Span.Slice(0, 6).ToArray().ShouldBe(pdu);
        seq.Length.ShouldBe(0);
    }

    private static byte[] CreateFrame(params byte[] payload)
    {
        byte[] frame = new byte[payload.Length + 2];
        Crc16Modbus.Append(payload, frame);
        return frame;
    }
}
