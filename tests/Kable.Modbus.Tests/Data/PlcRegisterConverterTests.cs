namespace Kable.Modbus.Tests.Data;

using Common.Testing.Traits;
using Kable.Modbus.Data;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class PlcRegisterConverterTests
{
    [Theory]
    [InlineData(PlcDataOrder.BigEndian, 0x1234, 0x5678)]
    [InlineData(PlcDataOrder.ByteSwap, 0x3412, 0x7856)]
    [InlineData(PlcDataOrder.WordSwap, 0x5678, 0x1234)]
    [InlineData(PlcDataOrder.LittleEndian, 0x7856, 0x3412)]
    public void ReadWriteUInt32_AllDataOrders_UseKnownLayout(PlcDataOrder order, ushort first, ushort second)
    {
        ushort[] registers = [first, second];
        PlcRegisterConverter.ReadUInt32(registers, order).ShouldBe(0x12345678u);
        ushort[] written = new ushort[2];
        PlcRegisterConverter.WriteUInt32(0x12345678, written, order);
        written.ShouldBe(registers);
    }

    [Theory]
    [InlineData(PlcDataOrder.BigEndian)]
    [InlineData(PlcDataOrder.ByteSwap)]
    [InlineData(PlcDataOrder.WordSwap)]
    [InlineData(PlcDataOrder.LittleEndian)]
    public void ReadWriteNumeric_AllDataOrders_RoundTrip(PlcDataOrder order)
    {
        ushort[] registers = new ushort[4];
        PlcRegisterConverter.WriteInt32(-1234567, registers, order);
        PlcRegisterConverter.ReadInt32(registers, order).ShouldBe(-1234567);
        PlcRegisterConverter.WriteSingle(-12.5f, registers, order);
        PlcRegisterConverter.ReadSingle(registers, order).ShouldBe(-12.5f);
        PlcRegisterConverter.WriteDouble(-12345.125, registers, order);
        PlcRegisterConverter.ReadDouble(registers, order).ShouldBe(-12345.125);
    }

    [Fact]
    public void FloatingPoint_Ieee754_PreservesNaNBits()
    {
        PlcRegisterConverter.ReadSingle(new ushort[] { 0x3F80, 0 }).ShouldBe(1.0f);
        PlcRegisterConverter.ReadDouble(new ushort[] { 0x3FF0, 0, 0, 0 }).ShouldBe(1.0);
        ushort[] data = [0x7FC0, 0x1234];
        var value = PlcRegisterConverter.ReadSingle(data);
        float.IsNaN(value).ShouldBeTrue();
        ushort[] written = new ushort[2];
        PlcRegisterConverter.WriteSingle(value, written);
        written.ShouldBe(data);
    }

    [Fact]
    public void ReadDouble_WordSwap_ReversesAllFourWords()
    {
        ushort[] normal = [0x4009, 0x21FB, 0x5444, 0x2D18];
        ushort[] reversed = [0x2D18, 0x5444, 0x21FB, 0x4009];
        PlcRegisterConverter.ReadDouble(normal).ShouldBe(Math.PI);
        PlcRegisterConverter.ReadDouble(reversed, PlcDataOrder.WordSwap).ShouldBe(Math.PI);
    }

    [Fact]
    public void ReadWrite_InvalidBuffersAndOrder_ThrowArgumentException()
    {
        Should.Throw<ArgumentException>(() => PlcRegisterConverter.ReadUInt32(new ushort[1]));
        Should.Throw<ArgumentException>(() => PlcRegisterConverter.WriteDouble(1, new ushort[3]));
        Should.Throw<ArgumentOutOfRangeException>(() => PlcRegisterConverter.ReadUInt32(new ushort[2], (PlcDataOrder)99));
    }

    [Fact]
    public void NumericConversion_AfterWarmup_AllocatesZeroBytes()
    {
        ushort[] registers = new ushort[4];
        for (int i = 0; i < 100; i++) PlcRegisterConverter.WriteDouble(i, registers);
        long before = GC.GetAllocatedBytesForCurrentThread();
        double sum = 0;
        for (int i = 0; i < 1000; i++)
        {
            PlcRegisterConverter.WriteDouble(i, registers, PlcDataOrder.LittleEndian);
            sum += PlcRegisterConverter.ReadDouble(registers, PlcDataOrder.LittleEndian);
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        sum.ShouldBe(499500);
        allocated.ShouldBe(0);
    }
}
