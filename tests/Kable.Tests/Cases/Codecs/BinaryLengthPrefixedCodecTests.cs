namespace Kable.Tests.Cases.Codecs;

using System;
using System.Buffers;
using System.Text;
using Kable.Codecs;
using Kable.Exceptions;
using Shouldly;
using Common.Testing.Traits;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class BinaryLengthPrefixedCodecTests
{
    [Fact]
    public void TryDecode_IncompleteHeader_ReturnsFalse()
    {
        var codec = new BinaryLengthPrefixedCodec(headerLength: 4, isBigEndian: false);
        byte[] bytes = new byte[] { 0x10, 0x00 }; // only 2 bytes
        var seq = new ReadOnlySequence<byte>(bytes);

        bool result = codec.TryDecode(ref seq, out var msg);

        result.ShouldBeFalse();
        msg.Length.ShouldBe(0);
        seq.Length.ShouldBe(2);
    }

    [Fact]
    public void TryDecode_IncompleteBody_ReturnsFalseAndPreservesCursor()
    {
        var codec = new BinaryLengthPrefixedCodec(headerLength: 4, isBigEndian: false);
        byte[] bytes = new byte[8];
        BitConverter.GetBytes(10).CopyTo(bytes, 0); // body length is 10, but only 4 body bytes follow
        Encoding.ASCII.GetBytes("ABCD").CopyTo(bytes, 4);
        var seq = new ReadOnlySequence<byte>(bytes);

        bool result = codec.TryDecode(ref seq, out var msg);

        result.ShouldBeFalse();
        msg.Length.ShouldBe(0);
        seq.Length.ShouldBe(8);
    }

    [Fact]
    public void TryDecode_LittleEndian_CompleteFrame_DecodesSuccessfully()
    {
        var codec = new BinaryLengthPrefixedCodec(headerLength: 4, isBigEndian: false);
        byte[] payload = Encoding.UTF8.GetBytes("MODBUS_PACKET_DATA");
        byte[] packet = new byte[4 + payload.Length];
        BitConverter.GetBytes(payload.Length).CopyTo(packet, 0);
        payload.CopyTo(packet, 4);

        var seq = new ReadOnlySequence<byte>(packet);

        bool result = codec.TryDecode(ref seq, out var msg);

        result.ShouldBeTrue();
        Encoding.UTF8.GetString(msg.Span).ShouldBe("MODBUS_PACKET_DATA");
        seq.Length.ShouldBe(0);
    }

    [Fact]
    public void TryDecode_BigEndian_CompleteFrame_DecodesSuccessfully()
    {
        var codec = new BinaryLengthPrefixedCodec(headerLength: 2, isBigEndian: true);
        byte[] payload = Encoding.UTF8.GetBytes("SENSOR_PAYLOAD");
        byte[] packet = new byte[2 + payload.Length];
        short length = (short)payload.Length;
        packet[0] = (byte)((length >> 8) & 0xFF);
        packet[1] = (byte)(length & 0xFF);
        payload.CopyTo(packet, 2);

        var seq = new ReadOnlySequence<byte>(packet);

        bool result = codec.TryDecode(ref seq, out var msg);

        result.ShouldBeTrue();
        Encoding.UTF8.GetString(msg.Span).ShouldBe("SENSOR_PAYLOAD");
        seq.Length.ShouldBe(0);
    }

    [Fact]
    public void TryDecode_ExceedingMaxFrameSize_ThrowsProtocolViolationException()
    {
        var codec = new BinaryLengthPrefixedCodec(headerLength: 4, isBigEndian: false, maxFrameSize: 50);
        byte[] packet = new byte[4];
        BitConverter.GetBytes(100).CopyTo(packet, 0); // 100 > 50
        var seq = new ReadOnlySequence<byte>(packet);

        Action act = () => codec.TryDecode(ref seq, out _);

        var ex = Should.Throw<ProtocolViolationException>(act);
        ex.Message.ShouldContain("Frame size limit exceeded");
    }

    [Fact]
    public void Encode_PrependsLengthHeaderCorrectly()
    {
        var codec = new BinaryLengthPrefixedCodec(headerLength: 4, isBigEndian: false);
        byte[] payload = Encoding.ASCII.GetBytes("COMMAND_DATA");

        var bufferWriter = new ArrayBufferWriter<byte>();
        codec.Encode(payload.AsMemory(), bufferWriter);

        byte[] written = bufferWriter.WrittenSpan.ToArray();
        written.Length.ShouldBe(4 + payload.Length);
        int decodedLength = BitConverter.ToInt32(written, 0);
        decodedLength.ShouldBe(payload.Length);
        Encoding.ASCII.GetString(written, 4, payload.Length).ShouldBe("COMMAND_DATA");
    }
}
