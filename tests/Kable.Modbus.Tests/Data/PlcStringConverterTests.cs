namespace Kable.Modbus.Tests.Data;

using Common.Testing.Traits;
using Kable.Modbus.Data;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class PlcStringConverterTests
{
    [Fact]
    public void ReadWriteString_Ascii_IsBigEndianAndZeroPadded()
    {
        ushort[] target = [0xFFFF, 0xFFFF, 0xFFFF];
        PlcRegisterConverter.WriteString("ABC", target);
        target.ShouldBe(new ushort[] { 0x4142, 0x4300, 0 });
        PlcRegisterConverter.ReadString(target).ShouldBe("ABC");
        PlcRegisterConverter.ReadString(target, trimNullPadding: false).ShouldBe("ABC\0\0\0");
    }

    [Theory]
    [InlineData(PlcDataOrder.BigEndian, 0x4142, 0x4344)]
    [InlineData(PlcDataOrder.ByteSwap, 0x4241, 0x4443)]
    [InlineData(PlcDataOrder.WordSwap, 0x4344, 0x4142)]
    [InlineData(PlcDataOrder.LittleEndian, 0x4443, 0x4241)]
    public void ReadWriteString_AllDataOrders_PreserveByteAndWordOrder(PlcDataOrder order, ushort first, ushort second)
    {
        ushort[] data = [first, second];
        PlcRegisterConverter.ReadString(data, order).ShouldBe("ABCD");
        ushort[] written = new ushort[2];
        PlcRegisterConverter.WriteString("ABCD", written, order);
        written.ShouldBe(data);
    }

    [Fact]
    public void WriteString_UnsupportedCharactersAndOverflow_DoNotModifyDestination()
    {
        ushort[] data = [0x1234];
        Should.Throw<ArgumentException>(() => PlcRegisterConverter.WriteString("ABC", data));
        Should.Throw<ArgumentException>(() => PlcRegisterConverter.WriteString("한", data));
        data[0].ShouldBe((ushort)0x1234);
    }

    [Fact]
    public void ReadString_NonAsciiBytes_ThrowsArgumentException()
    {
        Should.Throw<ArgumentException>(() => PlcRegisterConverter.ReadString(new ushort[] { 0x80FF }));
        PlcRegisterConverter.ReadString(Array.Empty<ushort>()).ShouldBe(string.Empty);
    }
}
