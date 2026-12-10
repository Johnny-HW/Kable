namespace Kable.Generators.Tests.Binary;

using System;
using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using Kable.Generators;
using Microsoft.CodeAnalysis;
using Xunit;

[BinaryPacket]
public readonly partial struct AllBigEndianPacket
{
    [WireField(0)] public byte U8 { get; init; }
    [WireField(1)] public sbyte I8 { get; init; }
    [WireField(2)] public ushort U16 { get; init; }
    [WireField(4)] public short I16 { get; init; }
    [WireField(6)] public uint U32 { get; init; }
    [WireField(10)] public int I32 { get; init; }
    [WireField(14)] public ulong U64 { get; init; }
    [WireField(22)] public long I64 { get; init; }
}

[BinaryPacket]
public partial struct AllLittleEndianPacket
{
    [WireField(0, WireEndianness.Little)] public byte U8 { get; set; }
    [WireField(1, WireEndianness.Little)] public sbyte I8 { get; set; }
    [WireField(2, WireEndianness.Little)] public ushort U16 { get; set; }
    [WireField(4, Endianness = WireEndianness.Little)] public short I16 { get; set; }
    [WireField(6, WireEndianness.Little)] public uint U32 { get; set; }
    [WireField(10, WireEndianness.Little)] public int I32 { get; set; }
    [WireField(14, WireEndianness.Little)] public ulong U64 { get; set; }
    [WireField(22, WireEndianness.Little)] public long I64 { get; set; }
}

[BinaryPacket]
internal partial struct FieldBackedPacket
{
    [WireField(0)] public byte Tag;
    [WireField(1, WireEndianness.Little)] public ushort Value;
}

public partial class OuterEnvelope
{
    [BinaryPacket]
    public readonly partial struct NestedPacket
    {
        [WireField(0)] public uint Header { get; init; }
        [WireField(4, WireEndianness.Little)] public ushort Footer { get; init; }
    }
}

[BinaryPacket(16)]
public readonly partial struct PaddedConstructorPacket
{
    [WireField(2, WireEndianness.Big)] public ushort HeaderTag { get; }
    [WireField(6, WireEndianness.Little)] public uint Sequence { get; }

    public PaddedConstructorPacket(ushort headerTag, uint sequence)
    {
        HeaderTag = headerTag;
        Sequence = sequence;
    }
}

public sealed class BinaryPacketGeneratorTests
{
    public static IEnumerable<object[]> PrimitiveRoundTripCases()
    {
        yield return new object[]
        {
            true,
            (byte)0xAB,
            (sbyte)-42,
            (ushort)0x1234,
            (short)-12345,
            0x89ABCDEFu,
            -0x12345678,
            0x0102030405060708UL,
            -0x0F1E2D3C4B5A6978L,
            new byte[]
            {
                0xAB, 0xD6,
                0x12, 0x34,
                0xCF, 0xC7,
                0x89, 0xAB, 0xCD, 0xEF,
                0xED, 0xCB, 0xA9, 0x88,
                0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08,
                0xF0, 0xE1, 0xD2, 0xC3, 0xB4, 0xA5, 0x96, 0x88
            }
        };

        yield return new object[]
        {
            false,
            (byte)0xAB,
            (sbyte)-42,
            (ushort)0x1234,
            (short)-12345,
            0x89ABCDEFu,
            -0x12345678,
            0x0102030405060708UL,
            -0x0F1E2D3C4B5A6978L,
            new byte[]
            {
                0xAB, 0xD6,
                0x34, 0x12,
                0xC7, 0xCF,
                0xEF, 0xCD, 0xAB, 0x89,
                0x88, 0xA9, 0xCB, 0xED,
                0x08, 0x07, 0x06, 0x05, 0x04, 0x03, 0x02, 0x01,
                0x88, 0x96, 0xA5, 0xB4, 0xC3, 0xD2, 0xE1, 0xF0
            }
        };
    }

    [Theory]
    [MemberData(nameof(PrimitiveRoundTripCases))]
    public void AllPrimitiveWidths_RoundTrip_MatchesExpectedWireBytes(
        bool bigEndian,
        byte u8,
        sbyte i8,
        ushort u16,
        short i16,
        uint u32,
        int i32,
        ulong u64,
        long i64,
        byte[] expectedBytes)
    {
        byte[] buffer = new byte[30];
        if (bigEndian)
        {
            AllBigEndianPacket.WireSize.Should().Be(30);
            var input = new AllBigEndianPacket
            {
                U8 = u8, I8 = i8, U16 = u16, I16 = i16,
                U32 = u32, I32 = i32, U64 = u64, I64 = i64
            };
            input.Write(buffer);
            buffer.Should().Equal(expectedBytes);

            AllBigEndianPacket.TryRead(buffer, out var decoded).Should().BeTrue();
            decoded.Should().Be(input);
        }
        else
        {
            AllLittleEndianPacket.WireSize.Should().Be(30);
            var input = new AllLittleEndianPacket
            {
                U8 = u8, I8 = i8, U16 = u16, I16 = i16,
                U32 = u32, I32 = i32, U64 = u64, I64 = i64
            };
            input.Write(buffer);
            buffer.Should().Equal(expectedBytes);

            AllLittleEndianPacket.TryRead(buffer, out var decoded).Should().BeTrue();
            decoded.Should().Be(input);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(15)]
    [InlineData(29)]
    public void TryRead_ShortBuffer_ReturnsFalseAndDefault(int length)
    {
        byte[] shortBuffer = new byte[length];
        AllBigEndianPacket.TryRead(shortBuffer, out var bigVal).Should().BeFalse();
        bigVal.Should().Be(default(AllBigEndianPacket));

        AllLittleEndianPacket.TryRead(shortBuffer, out var littleVal).Should().BeFalse();
        littleVal.Should().Be(default(AllLittleEndianPacket));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    [InlineData(29)]
    public void Write_ShortDestinationBuffer_ThrowsArgumentException(int length)
    {
        byte[] shortBuffer = new byte[length];
        var packet = new AllBigEndianPacket();
        Action act = () => packet.Write(shortBuffer);
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void PaddedConstructorPacket_ClearsPaddingBytesAndRoundTrips()
    {
        PaddedConstructorPacket.WireSize.Should().Be(16);
        byte[] buffer = Enumerable.Repeat((byte)0xFF, 16).ToArray();
        var input = new PaddedConstructorPacket(0xABCD, 0x11223344);

        input.Write(buffer);

        buffer[0].Should().Be(0);
        buffer[1].Should().Be(0);
        buffer[2].Should().Be(0xAB);
        buffer[3].Should().Be(0xCD);
        buffer[4].Should().Be(0);
        buffer[5].Should().Be(0);
        buffer[6].Should().Be(0x44);
        buffer[7].Should().Be(0x33);
        buffer[8].Should().Be(0x22);
        buffer[9].Should().Be(0x11);
        for (int i = 10; i < 16; i++)
        {
            buffer[i].Should().Be(0);
        }

        PaddedConstructorPacket.TryRead(buffer, out var decoded).Should().BeTrue();
        decoded.Should().Be(input);
    }

    [Fact]
    public void FieldBackedAndNestedPackets_RoundTripCorrectly()
    {
        FieldBackedPacket.WireSize.Should().Be(3);
        Span<byte> fieldBuf = stackalloc byte[FieldBackedPacket.WireSize];
        var fieldInput = new FieldBackedPacket { Tag = 0x7F, Value = 0x1234 };
        fieldInput.Write(fieldBuf);
        fieldBuf.ToArray().Should().Equal(new byte[] { 0x7F, 0x34, 0x12 });
        FieldBackedPacket.TryRead(fieldBuf, out var fieldOut).Should().BeTrue();
        fieldOut.Should().Be(fieldInput);

        OuterEnvelope.NestedPacket.WireSize.Should().Be(6);
        Span<byte> nestedBuf = stackalloc byte[OuterEnvelope.NestedPacket.WireSize];
        var nestedInput = new OuterEnvelope.NestedPacket { Header = 0x01020304, Footer = 0xABCD };
        nestedInput.Write(nestedBuf);
        nestedBuf.ToArray().Should().Equal(new byte[] { 0x01, 0x02, 0x03, 0x04, 0xCD, 0xAB });
        OuterEnvelope.NestedPacket.TryRead(nestedBuf, out var nestedOut).Should().BeTrue();
        nestedOut.Should().Be(nestedInput);
    }

    [Fact]
    public void TryReadAndWrite_AllocateZeroBytes()
    {
        Span<byte> wire = stackalloc byte[AllBigEndianPacket.WireSize];
        var packet = new AllBigEndianPacket { U8 = 1, U16 = 2, U32 = 3, U64 = 4 };
        packet.Write(wire);
        AllBigEndianPacket.TryRead(wire, out _);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            packet.Write(wire);
            AllBigEndianPacket.TryRead(wire, out var readBack);
            if (readBack.U16 != 2)
            {
                throw new InvalidOperationException("Unexpected value.");
            }
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        allocated.Should().Be(0);
    }
}
