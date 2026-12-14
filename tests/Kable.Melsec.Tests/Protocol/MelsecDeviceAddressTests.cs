namespace Kable.Melsec.Tests.Protocol;

using System;
using Common.Testing.Traits;
using Kable.Melsec.Protocol;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class MelsecDeviceAddressTests
{
    [Theory]
    [InlineData("D100", MelsecDeviceCode.D, 100)]
    [InlineData("d0", MelsecDeviceCode.D, 0)]
    [InlineData("M1234", MelsecDeviceCode.M, 1234)]
    [InlineData("R500", MelsecDeviceCode.R, 500)]
    [InlineData("ZR2048", MelsecDeviceCode.ZR, 2048)]
    [InlineData("Z3", MelsecDeviceCode.Z, 3)]
    [InlineData("TN15", MelsecDeviceCode.TN, 15)]
    [InlineData("CN42", MelsecDeviceCode.CN, 42)]
    [InlineData("L10", MelsecDeviceCode.L, 10)]
    [InlineData("F9", MelsecDeviceCode.F, 9)]
    [InlineData("SM400", MelsecDeviceCode.SM, 400)]
    [InlineData("SD0", MelsecDeviceCode.SD, 0)]
    public void Parse_DecimalDevices_ParsesBase10(string raw, MelsecDeviceCode expectedDevice, int expectedNo)
    {
        var parsed = MelsecDeviceAddress.Parse(raw);

        parsed.Device.ShouldBe(expectedDevice);
        parsed.HeadDeviceNo.ShouldBe(expectedNo);
        MelsecDeviceAddress.TryParse(raw, out var tryParsed).ShouldBeTrue();
        tryParsed.ShouldBe(parsed);
    }

    [Theory]
    [InlineData("X1A0", MelsecDeviceCode.X, 0x1A0)]
    [InlineData("x0f", MelsecDeviceCode.X, 0x0F)]
    [InlineData("Y10", MelsecDeviceCode.Y, 0x10)]
    [InlineData("B1FF", MelsecDeviceCode.B, 0x1FF)]
    [InlineData("W2A", MelsecDeviceCode.W, 0x2A)]
    [InlineData("SB1C", MelsecDeviceCode.SB, 0x1C)]
    [InlineData("SW0F0", MelsecDeviceCode.SW, 0x0F0)]
    public void Parse_HexadecimalDevices_ParsesBase16(string raw, MelsecDeviceCode expectedDevice, int expectedNo)
    {
        var parsed = MelsecDeviceAddress.Parse(raw);

        parsed.Device.ShouldBe(expectedDevice);
        parsed.HeadDeviceNo.ShouldBe(expectedNo);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("D")]
    [InlineData("X")]
    [InlineData("D1A0")]
    [InlineData("M0x10")]
    [InlineData("X0x10")]
    [InlineData("Q100")]
    [InlineData("D-1")]
    [InlineData("D 10")]
    [InlineData("X 1A")]
    public void Parse_InvalidAddress_ThrowsArgumentException(string raw)
    {
        MelsecDeviceAddress.TryParse(raw, out _).ShouldBeFalse();
        Should.Throw<ArgumentException>(() => MelsecDeviceAddress.Parse(raw));
    }
}
