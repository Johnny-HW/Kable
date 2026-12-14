namespace Kable.Tests.Plc;

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Core.Plc;
using Shouldly;
using Common.Testing.Traits;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class PlcCoreContractTests
{
    [Fact]
    public void PlcDataOrder_HasExpectedEnumValues()
    {
        ((int)PlcDataOrder.BigEndian).ShouldBe(0);
        ((int)PlcDataOrder.ByteSwap).ShouldBe(1);
        ((int)PlcDataOrder.WordSwap).ShouldBe(2);
        ((int)PlcDataOrder.LittleEndian).ShouldBe(3);
    }

    [Theory]
    [InlineData(PlcDataOrder.BigEndian, 0x1234, 0x5678)]
    [InlineData(PlcDataOrder.ByteSwap, 0x3412, 0x7856)]
    [InlineData(PlcDataOrder.WordSwap, 0x5678, 0x1234)]
    [InlineData(PlcDataOrder.LittleEndian, 0x7856, 0x3412)]
    public void UInt32_UsesExpectedLayoutAcrossAllOrders(PlcDataOrder order, ushort first, ushort second)
    {
        ushort[] registers = [first, second];
        PlcRegisterConverter.ReadUInt32(registers, order).ShouldBe(0x12345678u);
        ushort[] written = new ushort[2];
        PlcRegisterConverter.WriteUInt32(0x12345678u, written, order);
        written.ShouldBe(registers);
    }

    [Theory]
    [InlineData(PlcDataOrder.BigEndian)]
    [InlineData(PlcDataOrder.ByteSwap)]
    [InlineData(PlcDataOrder.WordSwap)]
    [InlineData(PlcDataOrder.LittleEndian)]
    public void NumericTypes_RoundTripAcrossAllOrders(PlcDataOrder order)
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
    public void FloatingPoint_PreservesIeee754AndNaNBits()
    {
        PlcRegisterConverter.ReadSingle([0x3F80, 0]).ShouldBe(1.0f);
        PlcRegisterConverter.ReadDouble([0x3FF0, 0, 0, 0]).ShouldBe(1.0);
        ushort[] nanRegisters = [0x7FC0, 0x1234];
        float nanValue = PlcRegisterConverter.ReadSingle(nanRegisters);
        float.IsNaN(nanValue).ShouldBeTrue();
        ushort[] written = new ushort[2];
        PlcRegisterConverter.WriteSingle(nanValue, written);
        written.ShouldBe(nanRegisters);
        ushort[] piBigEndian = [0x4009, 0x21FB, 0x5444, 0x2D18];
        ushort[] piWordSwap = [0x2D18, 0x5444, 0x21FB, 0x4009];
        PlcRegisterConverter.ReadDouble(piBigEndian, PlcDataOrder.BigEndian).ShouldBe(Math.PI);
        PlcRegisterConverter.ReadDouble(piWordSwap, PlcDataOrder.WordSwap).ShouldBe(Math.PI);
    }

    [Fact]
    public void NumericConverter_RejectsInvalidBuffersAndOrders()
    {
        Should.Throw<ArgumentException>(() => PlcRegisterConverter.ReadUInt32(new ushort[1]));
        Should.Throw<ArgumentException>(() => PlcRegisterConverter.WriteDouble(1.0, new ushort[3]));
        Should.Throw<ArgumentOutOfRangeException>(() => PlcRegisterConverter.ReadUInt32(new ushort[2], (PlcDataOrder)99));
    }

    [Fact]
    public void NumericConversion_DoesNotAllocateAfterWarmup()
    {
        ushort[] registers = new ushort[4];
        for (int i = 0; i < 64; i++)
        {
            PlcRegisterConverter.WriteDouble(i, registers, PlcDataOrder.LittleEndian);
            PlcRegisterConverter.WriteSingle(i, registers, PlcDataOrder.LittleEndian);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        double sum = 0;
        for (int i = 0; i < 500; i++)
        {
            PlcRegisterConverter.WriteDouble(i, registers, PlcDataOrder.LittleEndian);
            sum += PlcRegisterConverter.ReadDouble(registers, PlcDataOrder.LittleEndian);
            PlcRegisterConverter.WriteSingle(i, registers, PlcDataOrder.ByteSwap);
            sum += PlcRegisterConverter.ReadSingle(registers, PlcDataOrder.ByteSwap);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        sum.ShouldBe(249500.0);
        allocated.ShouldBe(0);
    }

    [Theory]
    [InlineData(PlcDataOrder.BigEndian, 0x4142, 0x4344)]
    [InlineData(PlcDataOrder.ByteSwap, 0x4241, 0x4443)]
    [InlineData(PlcDataOrder.WordSwap, 0x4344, 0x4142)]
    [InlineData(PlcDataOrder.LittleEndian, 0x4443, 0x4241)]
    public void StringConversion_HonorsAllDataOrders(PlcDataOrder order, ushort first, ushort second)
    {
        ushort[] data = [first, second];
        PlcRegisterConverter.ReadString(data, order).ShouldBe("ABCD");

        ushort[] written = new ushort[2];
        PlcRegisterConverter.WriteString("ABCD", written, order);
        written.ShouldBe(data);
    }

    [Fact]
    public void StringConversion_HandlesNullPaddingLongStringsAndValidation()
    {
        ushort[] target = [0xFFFF, 0xFFFF, 0xFFFF];
        PlcRegisterConverter.WriteString("ABC", target);
        target.ShouldBe(new ushort[] { 0x4142, 0x4300, 0 });
        PlcRegisterConverter.ReadString(target).ShouldBe("ABC");
        PlcRegisterConverter.ReadString(target, trimNullPadding: false).ShouldBe("ABC\0\0\0");
        PlcRegisterConverter.ReadString([]).ShouldBe(string.Empty);

        string longText = new string('K', 300);
        ushort[] longRegisters = new ushort[160];
        PlcRegisterConverter.WriteString(longText, longRegisters, PlcDataOrder.LittleEndian);
        PlcRegisterConverter.ReadString(longRegisters, PlcDataOrder.LittleEndian).ShouldBe(longText);

        ushort[] untouched = [0x1234];
        Should.Throw<ArgumentException>(() => PlcRegisterConverter.WriteString("ABC", untouched));
        Should.Throw<ArgumentException>(() => PlcRegisterConverter.WriteString("한", untouched));
        untouched[0].ShouldBe((ushort)0x1234);
        Should.Throw<ArgumentException>(() => PlcRegisterConverter.ReadString([0x80FF]));
    }

    [Fact]
    public void PlcReadResult_OkAndFailFactories_SetExpectedState()
    {
        var ok = PlcReadResult<int>.Ok(42);
        ok.IsSuccess.ShouldBeTrue();
        ok.Value.ShouldBe(42);
        ok.ErrorCode.ShouldBeNull();
        ok.ErrorMessage.ShouldBeNull();
        ok.Exception.ShouldBeNull();

        var ex = new TimeoutException("PLC timeout");
        var fail = PlcReadResult<int>.Fail("PLC_TIMEOUT", "Read timed out", ex);
        fail.IsSuccess.ShouldBeFalse();
        fail.Value.ShouldBe(0);
        fail.ErrorCode.ShouldBe("PLC_TIMEOUT");
        fail.ErrorMessage.ShouldBe("Read timed out");
        fail.Exception.ShouldBeSameAs(ex);
        ok.ShouldBe(PlcReadResult<int>.Ok(42));
    }

    [Fact]
    public async Task IPlcTagAccessor_ContractSupportsNonThrowingReadWriteAndCancellation()
    {
        IPlcTagAccessor accessor = new StubPlcTagAccessor();
        PlcReadResult<bool> writeResult = await accessor.TryWriteAsync("D100", 123, CancellationToken.None);
        writeResult.IsSuccess.ShouldBeTrue();
        writeResult.Value.ShouldBeTrue();
        PlcReadResult<int> readResult = await accessor.TryReadAsync<int>("D100", CancellationToken.None);
        readResult.IsSuccess.ShouldBeTrue();
        readResult.Value.ShouldBe(123);
        PlcReadResult<byte[]> bytesResult = await accessor.TryReadBytesAsync("DB1.DBB0", 4, CancellationToken.None);
        bytesResult.IsSuccess.ShouldBeTrue();
        bytesResult.Value.ShouldBe(new byte[] { 1, 2, 3, 4 });
        PlcReadResult<int> missing = await accessor.TryReadAsync<int>("MISSING", CancellationToken.None);
        missing.IsSuccess.ShouldBeFalse();
        missing.ErrorCode.ShouldBe("TAG_NOT_FOUND");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        PlcReadResult<int> canceled = await accessor.TryReadAsync<int>("D100", cts.Token);
        canceled.IsSuccess.ShouldBeFalse();
        canceled.ErrorCode.ShouldBe("CANCELED");
    }

    [Fact]
    public void IS7StructCodec_ContractRoundTripsSpanWithoutAllocation()
    {
        IS7StructCodec<SampleS7Status> codec = new SampleS7StatusCodec();
        codec.DbNumber.ShouldBe((ushort)10);
        codec.ByteLength.ShouldBe(6);
        Span<byte> wire = stackalloc byte[6];
        var input = new SampleS7Status(4096, -25);
        codec.WriteTo(input, wire);
        SampleS7Status decoded = codec.ReadFrom(wire);
        decoded.ShouldBe(input);
    }

    private sealed class StubPlcTagAccessor : IPlcTagAccessor
    {
        private readonly Dictionary<string, object?> _values = new(StringComparer.Ordinal);

        public Task<PlcReadResult<T>> TryReadAsync<T>(string address, CancellationToken ct = default) =>
            ct.IsCancellationRequested
                ? Task.FromResult(PlcReadResult<T>.Fail("CANCELED", "Operation canceled."))
                : _values.TryGetValue(address, out object? raw) && raw is T typed
                    ? Task.FromResult(PlcReadResult<T>.Ok(typed))
                    : Task.FromResult(PlcReadResult<T>.Fail("TAG_NOT_FOUND", $"Tag '{address}' not found."));

        public Task<PlcReadResult<byte[]>> TryReadBytesAsync(string address, int length, CancellationToken ct = default) =>
            ct.IsCancellationRequested
                ? Task.FromResult(PlcReadResult<byte[]>.Fail("CANCELED", "Operation canceled."))
                : Task.FromResult(PlcReadResult<byte[]>.Ok([1, 2, 3, 4]));

        public Task<PlcReadResult<bool>> TryWriteAsync<T>(string address, T value, CancellationToken ct = default)
        {
            if (ct.IsCancellationRequested)
                return Task.FromResult(PlcReadResult<bool>.Fail("CANCELED", "Operation canceled."));
            _values[address] = value;
            return Task.FromResult(PlcReadResult<bool>.Ok(true));
        }
    }

    private readonly record struct SampleS7Status(uint CycleCount, short Temperature);

    private sealed class SampleS7StatusCodec : IS7StructCodec<SampleS7Status>
    {
        public ushort DbNumber => 10;
        public int ByteLength => 6;

        public SampleS7Status ReadFrom(ReadOnlySpan<byte> source) => new(
            BinaryPrimitives.ReadUInt32BigEndian(source.Slice(0, 4)),
            BinaryPrimitives.ReadInt16BigEndian(source.Slice(4, 2)));

        public void WriteTo(SampleS7Status value, Span<byte> destination)
        {
            BinaryPrimitives.WriteUInt32BigEndian(destination.Slice(0, 4), value.CycleCount);
            BinaryPrimitives.WriteInt16BigEndian(destination.Slice(4, 2), value.Temperature);
        }
    }
}
