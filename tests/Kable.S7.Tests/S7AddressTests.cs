namespace Kable.S7.Tests;

using System;
using Kable.S7.Protocol;
using Xunit;

public sealed class S7AddressTests
{
    [Theory]
    [InlineData("DB1.DBB0", S7Area.DataBlock, (ushort)1, 0, (byte)0, S7AddressKind.Byte)]
    [InlineData("DB1.DBW2", S7Area.DataBlock, (ushort)1, 2, (byte)0, S7AddressKind.Word)]
    [InlineData("DB10.DBD4", S7Area.DataBlock, (ushort)10, 4, (byte)0, S7AddressKind.DWord)]
    [InlineData("DB1.DBX0.3", S7Area.DataBlock, (ushort)1, 0, (byte)3, S7AddressKind.Bit)]
    [InlineData("MW10", S7Area.Flags, (ushort)0, 10, (byte)0, S7AddressKind.Word)]
    [InlineData("MD20", S7Area.Flags, (ushort)0, 20, (byte)0, S7AddressKind.DWord)]
    [InlineData("MB0", S7Area.Flags, (ushort)0, 0, (byte)0, S7AddressKind.Byte)]
    [InlineData("M0.1", S7Area.Flags, (ushort)0, 0, (byte)1, S7AddressKind.Bit)]
    [InlineData("IB0", S7Area.Inputs, (ushort)0, 0, (byte)0, S7AddressKind.Byte)]
    [InlineData("I0.0", S7Area.Inputs, (ushort)0, 0, (byte)0, S7AddressKind.Bit)]
    [InlineData("QB0", S7Area.Outputs, (ushort)0, 0, (byte)0, S7AddressKind.Byte)]
    [InlineData("Q1.7", S7Area.Outputs, (ushort)0, 1, (byte)7, S7AddressKind.Bit)]
    [InlineData(" db2.dbx12.7 ", S7Area.DataBlock, (ushort)2, 12, (byte)7, S7AddressKind.Bit)]
    [InlineData("mx5.4", S7Area.Flags, (ushort)0, 5, (byte)4, S7AddressKind.Bit)]
    [InlineData("iw6", S7Area.Inputs, (ushort)0, 6, (byte)0, S7AddressKind.Word)]
    [InlineData("qd8", S7Area.Outputs, (ushort)0, 8, (byte)0, S7AddressKind.DWord)]
    public void Parse_ValidAddresses_ExtractsExpectedComponents(
        string input,
        S7Area expectedArea,
        ushort expectedDb,
        int expectedByte,
        byte expectedBit,
        S7AddressKind expectedKind)
    {
        var parsed = S7Address.Parse(input);

        Assert.Equal(expectedArea, parsed.Area);
        Assert.Equal(expectedDb, parsed.DbNumber);
        Assert.Equal(expectedByte, parsed.ByteOffset);
        Assert.Equal(expectedBit, parsed.BitOffset);
        Assert.Equal(expectedKind, parsed.Kind);
        Assert.Equal((expectedByte * 8) + expectedBit, parsed.BitAddress);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("DB0.DBB0")]
    [InlineData("DB1.DBX0.8")]
    [InlineData("DB1.DBZ0")]
    [InlineData("DB1.DBB")]
    [InlineData("M0")]
    [InlineData("M0.8")]
    [InlineData("I1.2.3")]
    [InlineData("X0")]
    [InlineData("DB1.DBB-1")]
    [InlineData("DB1.DBB2097152")]
    public void TryParse_InvalidAddresses_ReturnsFalseAndParseThrows(string input)
    {
        Assert.False(S7Address.TryParse(input, out var parsed));
        Assert.Null(parsed);
        Assert.Throws<FormatException>(() => S7Address.Parse(input));
    }

    [Fact]
    public void Parse_NullAddress_ThrowsArgumentNullException()
    {
        Assert.False(S7Address.TryParse(null, out _));
        Assert.Throws<ArgumentNullException>(() => S7Address.Parse(null!));
    }
}
