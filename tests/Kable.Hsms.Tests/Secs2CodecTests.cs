namespace Kable.Hsms.Tests;

using System;
using Common.Testing.Traits;
using Kable.Exceptions;
using Kable.Hsms.Secs2;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class Secs2CodecTests
{
    [Fact]
    public void RoundTrip_AllSupportedFormats_PreservesValues()
    {
        var original = SecsItem.L(
            SecsItem.A("EQUIP-01"),
            SecsItem.B(0x01, 0xAB, 0xFF),
            SecsItem.Bool(true, false, true),
            SecsItem.I1(-128, 0, 127),
            SecsItem.I2(-32768, 1234, 32767),
            SecsItem.I4(int.MinValue, -42, int.MaxValue),
            SecsItem.I8(long.MinValue, 9876543210L, long.MaxValue),
            SecsItem.U1(0, 128, 255),
            SecsItem.U2(0, 5000, ushort.MaxValue),
            SecsItem.U4(0u, 123456u, uint.MaxValue),
            SecsItem.U8(0UL, 999999999999UL, ulong.MaxValue),
            SecsItem.F4(-1.5f, 3.25f),
            SecsItem.F8(-123.456789, 1e-9),
            SecsItem.L());

        byte[] encoded = Secs2Encoder.Encode(original);
        var decoded = Secs2Decoder.Decode(encoded);

        decoded.Format.ShouldBe(SecsItemFormat.List);
        decoded.Count.ShouldBe(14);
        decoded[0].GetString().ShouldBe("EQUIP-01");
        decoded[1].GetBytes().ToArray().ShouldBe(new byte[] { 0x01, 0xAB, 0xFF });
        decoded[2].GetBooleans().ToArray().ShouldBe(new[] { true, false, true });
        decoded[3].GetI1Array().ToArray().ShouldBe(new sbyte[] { -128, 0, 127 });
        decoded[4].GetI2Array().ToArray().ShouldBe(new short[] { -32768, 1234, 32767 });
        decoded[5].GetI4Array().ToArray().ShouldBe(new[] { int.MinValue, -42, int.MaxValue });
        decoded[6].GetI8Array().ToArray().ShouldBe(new[] { long.MinValue, 9876543210L, long.MaxValue });
        decoded[7].GetU1Array().ToArray().ShouldBe(new byte[] { 0, 128, 255 });
        decoded[8].GetU2Array().ToArray().ShouldBe(new ushort[] { 0, 5000, ushort.MaxValue });
        decoded[9].GetU4Array().ToArray().ShouldBe(new[] { 0u, 123456u, uint.MaxValue });
        decoded[10].GetU8Array().ToArray().ShouldBe(new[] { 0UL, 999999999999UL, ulong.MaxValue });
        decoded[11].GetF4Array().ToArray().ShouldBe(new[] { -1.5f, 3.25f });
        decoded[12].GetF8Array().ToArray().ShouldBe(new[] { -123.456789, 1e-9 });
        decoded[13].Count.ShouldBe(0);
    }

    [Fact]
    public void EncodeDecode_OneTwoAndThreeByteLengths_WorksCorrectly()
    {
        // 1-byte length (<= 255)
        var small = SecsItem.A(new string('A', 200));
        byte[] smallBytes = Secs2Encoder.Encode(small);
        smallBytes[0].ShouldBe((byte)0x41);
        smallBytes[1].ShouldBe((byte)200);
        Secs2Decoder.Decode(smallBytes).GetString().Length.ShouldBe(200);

        // 2-byte length (256..65535)
        var medium = SecsItem.B(new byte[300]);
        byte[] mediumBytes = Secs2Encoder.Encode(medium);
        mediumBytes[0].ShouldBe((byte)0x22);
        mediumBytes[1].ShouldBe((byte)0x01);
        mediumBytes[2].ShouldBe((byte)0x2C);
        Secs2Decoder.Decode(mediumBytes).Count.ShouldBe(300);

        // 3-byte length (>= 65536)
        var largeData = new byte[70_000];
        largeData[0] = 0x5A;
        largeData[^1] = 0xA5;
        byte[] largeBytes = Secs2Encoder.Encode(SecsItem.B(largeData));
        largeBytes[0].ShouldBe((byte)0x23);
        largeBytes[1].ShouldBe((byte)0x01);
        largeBytes[2].ShouldBe((byte)0x11);
        largeBytes[3].ShouldBe((byte)0x70);
        var decodedLarge = Secs2Decoder.Decode(largeBytes);
        decodedLarge.Count.ShouldBe(70_000);
        decodedLarge.GetBytes()[0].ShouldBe((byte)0x5A);
        decodedLarge.GetBytes()[^1].ShouldBe((byte)0xA5);
    }

    [Fact]
    public void Decode_NonMinimalThreeByteLength_IsAccepted()
    {
        // Ascii with 3-byte length header encoding length 2 ("OK")
        byte[] raw = [0x43, 0x00, 0x00, 0x02, (byte)'O', (byte)'K'];
        var decoded = Secs2Decoder.Decode(raw);
        decoded.GetString().ShouldBe("OK");
    }

    [Fact]
    public void NestingDepthLimit_OverLimit_RejectsOnEncodeAndDecode()
    {
        SecsItem withinLimit = SecsItem.U4(1);
        for (int i = 0; i < Secs2Encoder.DefaultMaxDepth; i++)
        {
            withinLimit = SecsItem.L(withinLimit);
        }

        byte[] encoded = Secs2Encoder.Encode(withinLimit);
        var decoded = Secs2Decoder.Decode(encoded);
        decoded.Format.ShouldBe(SecsItemFormat.List);

        var overLimit = SecsItem.L(withinLimit);
        Should.Throw<ProtocolViolationException>(() => Secs2Encoder.Encode(overLimit));

        // Craft depth 65 raw payload: 65 nested <L [1]> followed by <L [0]>
        byte[] rawOver = new byte[(Secs2Encoder.DefaultMaxDepth + 2) * 2];
        for (int i = 0; i <= Secs2Encoder.DefaultMaxDepth; i++)
        {
            rawOver[i * 2] = 0x01;
            rawOver[i * 2 + 1] = 0x01;
        }
        rawOver[^2] = 0x01;
        rawOver[^1] = 0x00;

        Should.Throw<ProtocolViolationException>(() => Secs2Decoder.Decode(rawOver));
    }

    [Fact]
    public void Decode_MalformedPayloads_ThrowProtocolViolation()
    {
        Should.Throw<ProtocolViolationException>(() => Secs2Decoder.Decode(ReadOnlySpan<byte>.Empty));
        Should.Throw<ProtocolViolationException>(() => Secs2Decoder.Decode([0x40, 0x01, (byte)'A'])); // lenBytes == 0
        Should.Throw<ProtocolViolationException>(() => Secs2Decoder.Decode([0x41, 0x05, (byte)'A', (byte)'B'])); // truncated
        Should.Throw<ProtocolViolationException>(() => Secs2Decoder.Decode([0x71, 0x03, 0x00, 0x00, 0x01])); // I4 len 3
        Should.Throw<ProtocolViolationException>(() => Secs2Decoder.Decode([0x41, 0x01, (byte)'A', 0x00])); // trailing byte
        Should.Throw<ProtocolViolationException>(() => Secs2Decoder.Decode([0xFC, 0x01, 0x00])); // unknown format
    }

    [Fact]
    public void Jis8_AsciiAndHalfWidthKatakana_RoundTripsCleanly()
    {
        const string text = "LOT-01 ｱｲｳｴｵ";
        var item = SecsItem.Jis8(text);
        item.Format.ShouldBe(SecsItemFormat.Jis8);
        item.Count.ShouldBe(text.Length);

        byte[] encoded = Secs2Encoder.Encode(item);
        encoded[0].ShouldBe((byte)((byte)SecsItemFormat.Jis8 | 1));

        var decoded = Secs2Decoder.Decode(encoded);
        decoded.Format.ShouldBe(SecsItemFormat.Jis8);
        decoded.GetString().ShouldBe(text);
    }

    [Fact]
    public void DecodeFromMemory_LargeBinaryAndAscii_SlicesZeroCopyIntoSourceBuffer()
    {
        byte[] binaryPayload = new byte[70_000];
        binaryPayload[0] = 0x12;
        binaryPayload[^1] = 0x34;

        var message = SecsItem.L(
            SecsItem.A("WAFER-MAP-HEADER"),
            SecsItem.B(binaryPayload.AsMemory()));

        byte[] wire = Secs2Encoder.Encode(message);
        var decoded = Secs2Decoder.Decode(wire.AsMemory());

        ReadOnlyMemory<byte> asciiMemory = decoded[0].GetMemory();
        ReadOnlyMemory<byte> binaryMemory = decoded[1].GetMemory();

        System.Runtime.InteropServices.MemoryMarshal.TryGetArray(asciiMemory, out var asciiSeg).ShouldBeTrue();
        asciiSeg.Array.ShouldBeSameAs(wire);
        decoded[0].GetString().ShouldBe("WAFER-MAP-HEADER");

        System.Runtime.InteropServices.MemoryMarshal.TryGetArray(binaryMemory, out var binarySeg).ShouldBeTrue();
        binarySeg.Array.ShouldBeSameAs(wire);
        binaryMemory.Length.ShouldBe(70_000);
        binaryMemory.Span[0].ShouldBe((byte)0x12);
        binaryMemory.Span[^1].ShouldBe((byte)0x34);
    }
}
