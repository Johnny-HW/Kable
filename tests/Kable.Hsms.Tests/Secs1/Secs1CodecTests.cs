namespace Kable.Hsms.Tests.Secs1;

using System;
using System.Buffers;
using System.Buffers.Binary;
using Common.Testing.Traits;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs1;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class Secs1CodecTests
{
    [Theory]
    [InlineData(false, 0, false, 1, 1, true, 1, 0x0000_0001u)]
    [InlineData(true, 32767, true, 127, 255, false, 32767, 0xDEAD_BEEFu)]
    [InlineData(true, 42, false, 6, 11, true, 0, 0x1234_5678u)]
    [InlineData(false, 100, true, 1, 13, false, 5, 0x00FF_00FFu)]
    public void BlockHeader_RoundTrip_PreservesAllFields(
        bool rBit,
        ushort deviceId,
        bool wBit,
        byte stream,
        byte function,
        bool eBit,
        ushort blockNumber,
        uint systemBytes)
    {
        var original = new Secs1BlockHeader(rBit, deviceId, wBit, stream, function, eBit, blockNumber, systemBytes);
        byte[] wire = new byte[Secs1BlockHeader.HeaderSize];
        original.WriteTo(wire);

        var decoded = Secs1BlockHeader.ReadFrom(wire);
        decoded.ShouldBe(original);

        var hsms = decoded.ToHsmsHeader();
        hsms.SessionId.ShouldBe(deviceId);
        hsms.WBit.ShouldBe(wBit);
        hsms.Stream.ShouldBe(stream);
        hsms.Function.ShouldBe(function);
        hsms.SystemBytes.ShouldBe(systemBytes);
    }

    [Theory]
    [InlineData(0x8000, 1, 1)]
    [InlineData(1, 0x80, 1)]
    [InlineData(1, 1, 0x8000)]
    public void BlockHeader_OutOfRangeField_ThrowsArgumentOutOfRange(int deviceId, int stream, int blockNumber)
    {
        var header = new Secs1BlockHeader(false, (ushort)deviceId, false, (byte)stream, 1, true, (ushort)blockNumber, 1);
        byte[] buffer = new byte[Secs1BlockHeader.HeaderSize];
        Should.Throw<ArgumentOutOfRangeException>(() => header.WriteTo(buffer));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(128)]
    [InlineData(244)]
    public void BlockCodec_EncodeAndDecode_ValidPayloadLengthsAndChecksum(int payloadLength)
    {
        byte[] payload = new byte[payloadLength];
        for (int i = 0; i < payloadLength; i++)
        {
            payload[i] = (byte)((i * 31 + 7) & 0xFF);
        }

        var header = new Secs1BlockHeader(true, 12, true, 6, 11, true, 1, 0xCAFE_BABEu);
        var writer = new ArrayBufferWriter<byte>();
        Secs1BlockCodec.EncodeBlock(header, payload, writer);

        byte[] wire = writer.WrittenSpan.ToArray();
        wire.Length.ShouldBe(1 + 10 + payloadLength + 2);
        wire[0].ShouldBe((byte)(10 + payloadLength));

        var status = Secs1BlockCodec.TryDecodeBlock(wire, out var decodedHeader, out var decodedPayload, out int consumed);
        status.ShouldBe(Secs1BlockDecodeStatus.Decoded);
        consumed.ShouldBe(wire.Length);
        decodedHeader.ShouldBe(header);
        decodedPayload.ToArray().ShouldBe(payload);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(9)]
    [InlineData(255)]
    public void BlockCodec_InvalidBlockLengthByte_ReturnsInvalidLength(byte badLength)
    {
        byte[] wire = new byte[16];
        wire[0] = badLength;

        var status = Secs1BlockCodec.TryDecodeBlock(wire, out _, out _, out int consumed);
        status.ShouldBe(Secs1BlockDecodeStatus.InvalidLength);
        consumed.ShouldBe(1);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(10)]
    [InlineData(15)]
    public void BlockCodec_CorruptedByte_ReturnsChecksumMismatch(int corruptIndex)
    {
        var header = new Secs1BlockHeader(false, 5, true, 1, 1, true, 1, 0x1122_3344u);
        byte[] payload = [0x01, 0x02, 0x03, 0x04];
        byte[] wire = Secs1BlockCodec.EncodeBlockToArray(header, payload);

        wire[corruptIndex] ^= 0xFF;

        var status = Secs1BlockCodec.TryDecodeBlock(wire, out _, out _, out int consumed);
        status.ShouldBe(Secs1BlockDecodeStatus.ChecksumMismatch);
        consumed.ShouldBe(wire.Length);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(244, 1)]
    [InlineData(245, 2)]
    [InlineData(488, 2)]
    [InlineData(489, 3)]
    [InlineData(1000, 5)]
    public void SegmentMessage_LargePayload_SplitsInto244ByteBlocksWithProperEBits(int bodyLength, int expectedBlocks)
    {
        byte[] body = new byte[bodyLength];
        for (int i = 0; i < bodyLength; i++)
        {
            body[i] = (byte)(i & 0xFF);
        }

        var msg = HsmsMessage.CreateData(7, 2, 21, replyExpected: true, systemBytes: 0x0001_0002u, body);
        var blocks = Secs1BlockCodec.SegmentMessage(msg, rBit: false);

        blocks.Length.ShouldBe(expectedBlocks);
        int reassembledLength = 0;
        for (int i = 0; i < blocks.Length; i++)
        {
            blocks[i].Header.BlockNumber.ShouldBe((ushort)(i + 1));
            blocks[i].Header.EBit.ShouldBe(i == blocks.Length - 1);
            blocks[i].Header.DeviceId.ShouldBe((ushort)7);
            blocks[i].Header.RBit.ShouldBeFalse();
            blocks[i].Payload.Length.ShouldBeLessThanOrEqualTo(Secs1BlockCodec.MaxPayloadPerBlock);
            reassembledLength += blocks[i].Payload.Length;
        }

        reassembledLength.ShouldBe(bodyLength);
    }
}
