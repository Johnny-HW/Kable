namespace Kable.S7.Tests;

using System;
using Common.Testing.Traits;
using Kable.S7.Protocol;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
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

        parsed.Area.ShouldBe(expectedArea);
        parsed.DbNumber.ShouldBe(expectedDb);
        parsed.ByteOffset.ShouldBe(expectedByte);
        parsed.BitOffset.ShouldBe(expectedBit);
        parsed.Kind.ShouldBe(expectedKind);
        parsed.BitAddress.ShouldBe((expectedByte * 8) + expectedBit);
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
        S7Address.TryParse(input, out var parsed).ShouldBeFalse();
        parsed.ShouldBeNull();
        Should.Throw<FormatException>(() => S7Address.Parse(input));
    }

    [Fact]
    public void Parse_NullAddress_ThrowsArgumentNullException()
    {
        S7Address.TryParse(null, out _).ShouldBeFalse();
        Should.Throw<ArgumentNullException>(() => S7Address.Parse(null!));
    }
}
