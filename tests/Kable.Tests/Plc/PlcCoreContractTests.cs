namespace Kable.Tests.Plc;

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Core.Plc;
using Xunit;

public sealed class PlcCoreContractTests
{
    [Fact]
    public void PlcDataOrder_HasExpectedEnumValues()
    {
        Assert.Equal(0, (int)PlcDataOrder.BigEndian);
        Assert.Equal(1, (int)PlcDataOrder.ByteSwap);
        Assert.Equal(2, (int)PlcDataOrder.WordSwap);
        Assert.Equal(3, (int)PlcDataOrder.LittleEndian);
    }

    [Theory]
    [InlineData(PlcDataOrder.BigEndian, 0x1234, 0x5678)]
    [InlineData(PlcDataOrder.ByteSwap, 0x3412, 0x7856)]
    [InlineData(PlcDataOrder.WordSwap, 0x5678, 0x1234)]
    [InlineData(PlcDataOrder.LittleEndian, 0x7856, 0x3412)]
    public void UInt32_UsesExpectedLayoutAcrossAllOrders(PlcDataOrder order, ushort first, ushort second)
    {
        ushort[] registers = [first, second];
        Assert.Equal(0x12345678u, PlcRegisterConverter.ReadUInt32(registers, order));
        ushort[] written = new ushort[2];
        PlcRegisterConverter.WriteUInt32(0x12345678u, written, order);
        Assert.Equal(registers, written);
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
        Assert.Equal(-1234567, PlcRegisterConverter.ReadInt32(registers, order));
        PlcRegisterConverter.WriteSingle(-12.5f, registers, order);
        Assert.Equal(-12.5f, PlcRegisterConverter.ReadSingle(registers, order));
        PlcRegisterConverter.WriteDouble(-12345.125, registers, order);
        Assert.Equal(-12345.125, PlcRegisterConverter.ReadDouble(registers, order));
    }

    [Fact]
    public void FloatingPoint_PreservesIeee754AndNaNBits()
    {
        Assert.Equal(1.0f, PlcRegisterConverter.ReadSingle([0x3F80, 0]));
        Assert.Equal(1.0, PlcRegisterConverter.ReadDouble([0x3FF0, 0, 0, 0]));
        ushort[] nanRegisters = [0x7FC0, 0x1234];
        float nanValue = PlcRegisterConverter.ReadSingle(nanRegisters);
        Assert.True(float.IsNaN(nanValue));
        ushort[] written = new ushort[2];
        PlcRegisterConverter.WriteSingle(nanValue, written);
        Assert.Equal(nanRegisters, written);
        ushort[] piBigEndian = [0x4009, 0x21FB, 0x5444, 0x2D18];
        ushort[] piWordSwap = [0x2D18, 0x5444, 0x21FB, 0x4009];
        Assert.Equal(Math.PI, PlcRegisterConverter.ReadDouble(piBigEndian, PlcDataOrder.BigEndian));
        Assert.Equal(Math.PI, PlcRegisterConverter.ReadDouble(piWordSwap, PlcDataOrder.WordSwap));
    }

    [Fact]
    public void NumericConverter_RejectsInvalidBuffersAndOrders()
    {
        Assert.Throws<ArgumentException>(() => PlcRegisterConverter.ReadUInt32(new ushort[1]));
        Assert.Throws<ArgumentException>(() => PlcRegisterConverter.WriteDouble(1.0, new ushort[3]));
        Assert.Throws<ArgumentOutOfRangeException>(() => PlcRegisterConverter.ReadUInt32(new ushort[2], (PlcDataOrder)99));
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
        Assert.Equal(249500.0, sum);
        Assert.Equal(0, allocated);
    }

    [Theory]
    [InlineData(PlcDataOrder.BigEndian, 0x4142, 0x4344)]
    [InlineData(PlcDataOrder.ByteSwap, 0x4241, 0x4443)]
    [InlineData(PlcDataOrder.WordSwap, 0x4344, 0x4142)]
    [InlineData(PlcDataOrder.LittleEndian, 0x4443, 0x4241)]
    public void StringConversion_HonorsAllDataOrders(PlcDataOrder order, ushort first, ushort second)
    {
        ushort[] data = [first, second];
        Assert.Equal("ABCD", PlcRegisterConverter.ReadString(data, order));

        ushort[] written = new ushort[2];
        PlcRegisterConverter.WriteString("ABCD", written, order);
        Assert.Equal(data, written);
    }

    [Fact]
    public void StringConversion_HandlesNullPaddingLongStringsAndValidation()
    {
        ushort[] target = [0xFFFF, 0xFFFF, 0xFFFF];
        PlcRegisterConverter.WriteString("ABC", target);
        Assert.Equal(new ushort[] { 0x4142, 0x4300, 0 }, target);
        Assert.Equal("ABC", PlcRegisterConverter.ReadString(target));
        Assert.Equal("ABC\0\0\0", PlcRegisterConverter.ReadString(target, trimNullPadding: false));
        Assert.Equal(string.Empty, PlcRegisterConverter.ReadString([]));

        string longText = new string('K', 300);
        ushort[] longRegisters = new ushort[160];
        PlcRegisterConverter.WriteString(longText, longRegisters, PlcDataOrder.LittleEndian);
        Assert.Equal(longText, PlcRegisterConverter.ReadString(longRegisters, PlcDataOrder.LittleEndian));

        ushort[] untouched = [0x1234];
        Assert.Throws<ArgumentException>(() => PlcRegisterConverter.WriteString("ABC", untouched));
        Assert.Throws<ArgumentException>(() => PlcRegisterConverter.WriteString("한", untouched));
        Assert.Equal((ushort)0x1234, untouched[0]);
        Assert.Throws<ArgumentException>(() => PlcRegisterConverter.ReadString([0x80FF]));
    }

    [Fact]
    public void PlcReadResult_OkAndFailFactories_SetExpectedState()
    {
        var ok = PlcReadResult<int>.Ok(42);
        Assert.True(ok.IsSuccess);
        Assert.Equal(42, ok.Value);
        Assert.Null(ok.ErrorCode);
        Assert.Null(ok.ErrorMessage);
        Assert.Null(ok.Exception);

        var ex = new TimeoutException("PLC timeout");
        var fail = PlcReadResult<int>.Fail("PLC_TIMEOUT", "Read timed out", ex);
        Assert.False(fail.IsSuccess);
        Assert.Equal(0, fail.Value);
        Assert.Equal("PLC_TIMEOUT", fail.ErrorCode);
        Assert.Equal("Read timed out", fail.ErrorMessage);
        Assert.Same(ex, fail.Exception);
        Assert.Equal(PlcReadResult<int>.Ok(42), ok);
    }

    [Fact]
    public async Task IPlcTagAccessor_ContractSupportsNonThrowingReadWriteAndCancellation()
    {
        IPlcTagAccessor accessor = new StubPlcTagAccessor();
        PlcReadResult<bool> writeResult = await accessor.TryWriteAsync("D100", 123, CancellationToken.None);
        Assert.True(writeResult.IsSuccess);
        Assert.True(writeResult.Value);
        PlcReadResult<int> readResult = await accessor.TryReadAsync<int>("D100", CancellationToken.None);
        Assert.True(readResult.IsSuccess);
        Assert.Equal(123, readResult.Value);
        PlcReadResult<byte[]> bytesResult = await accessor.TryReadBytesAsync("DB1.DBB0", 4, CancellationToken.None);
        Assert.True(bytesResult.IsSuccess);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, bytesResult.Value);
        PlcReadResult<int> missing = await accessor.TryReadAsync<int>("MISSING", CancellationToken.None);
        Assert.False(missing.IsSuccess);
        Assert.Equal("TAG_NOT_FOUND", missing.ErrorCode);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        PlcReadResult<int> canceled = await accessor.TryReadAsync<int>("D100", cts.Token);
        Assert.False(canceled.IsSuccess);
        Assert.Equal("CANCELED", canceled.ErrorCode);
    }

    [Fact]
    public void IS7StructCodec_ContractRoundTripsSpanWithoutAllocation()
    {
        IS7StructCodec<SampleS7Status> codec = new SampleS7StatusCodec();
        Assert.Equal((ushort)10, codec.DbNumber);
        Assert.Equal(6, codec.ByteLength);
        Span<byte> wire = stackalloc byte[6];
        var input = new SampleS7Status(4096, -25);
        codec.WriteTo(input, wire);
        SampleS7Status decoded = codec.ReadFrom(wire);
        Assert.Equal(input, decoded);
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
