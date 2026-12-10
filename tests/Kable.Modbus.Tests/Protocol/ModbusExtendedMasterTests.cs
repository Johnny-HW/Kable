namespace Kable.Modbus.Tests.Protocol;

using System.Buffers.Binary;
using Kable.Modbus.Data;
using Kable.Modbus.Messages;
using Kable.Modbus.Rtu;
using Kable.Modbus.Tests.Coils;
using Kable.Modbus.Tests.Rtu;
using Xunit;

public sealed class ModbusExtendedMasterTests
{
    [Fact]
    public async Task MaskWriteRegister_SendsFc22AndValidatesEcho()
    {
        var session = new ReplySession(r => new(r.TransactionId, r.UnitId, r.FunctionCode, r.Payload));
        await using var master = new ModbusTcpMaster(session, new ModbusTcpOptions());
        IModbusExtendedMaster extended = master;

        await extended.MaskWriteRegisterAsync(0x0010, 0x00F2, 0x0025);

        Assert.Equal((byte)22, session.Request!.FunctionCode);
        Assert.Equal(new byte[] { 0x00, 0x10, 0x00, 0xF2, 0x00, 0x25 }, session.Request.Payload.ToArray());
    }

    [Fact]
    public async Task MaskWriteRegister_RejectsMismatchedEcho()
    {
        var session = new ReplySession(r => new(r.TransactionId, r.UnitId, r.FunctionCode, new byte[] { 0, 16, 0, 0, 0, 0 }));
        await using var master = new ModbusTcpMaster(session, new ModbusTcpOptions());

        await Assert.ThrowsAsync<ModbusException>(() => master.MaskWriteRegisterAsync(0x0010, 0x00F2, 0x0025));
    }

    [Fact]
    public async Task ReadWriteMultipleRegisters_SendsFc23AndValidatesLimits()
    {
        var session = new ReplySession(r => new(r.TransactionId, r.UnitId, r.FunctionCode, new byte[] { 4, 0x11, 0x22, 0x33, 0x44 }));
        await using var master = new ModbusTcpMaster(session, new ModbusTcpOptions());

        ushort[] read = await master.ReadWriteMultipleRegistersAsync(10, 2, 20, new ushort[] { 0xAAAA, 0xBBBB });

        Assert.Equal(new ushort[] { 0x1122, 0x3344 }, read);
        Assert.Equal((byte)23, session.Request!.FunctionCode);
        Assert.Equal(
            new byte[] { 0, 10, 0, 2, 0, 20, 0, 2, 4, 0xAA, 0xAA, 0xBB, 0xBB },
            session.Request.Payload.ToArray());

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            master.ReadWriteMultipleRegistersAsync(0, 126, 0, new ushort[] { 1 }));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            master.ReadWriteMultipleRegistersAsync(0, 1, 0, new ushort[122]));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            master.ReadWriteMultipleRegistersAsync(0, 1, 0, ReadOnlyMemory<ushort>.Empty));
    }

    [Theory]
    [InlineData(124, new[] { 124 })]
    [InlineData(125, new[] { 125 })]
    [InlineData(126, new[] { 125, 1 })]
    [InlineData(251, new[] { 125, 125, 1 })]
    public async Task ReadHoldingAndInputChunked_SplitsAt125Boundary(int totalCount, int[] expectedChunks)
    {
        var holdingRequests = new List<(ushort Addr, ushort Qty)>();
        var holdingSession = new ReplySession(r =>
        {
            ushort addr = BinaryPrimitives.ReadUInt16BigEndian(r.Payload.Span[..2]);
            ushort qty = BinaryPrimitives.ReadUInt16BigEndian(r.Payload.Span[2..4]);
            holdingRequests.Add((addr, qty));
            byte[] payload = new byte[1 + qty * 2];
            payload[0] = (byte)(qty * 2);
            for (int i = 0; i < qty; i++)
            {
                BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(1 + i * 2, 2), (ushort)(addr + i));
            }
            return new(r.TransactionId, r.UnitId, r.FunctionCode, payload);
        });

        await using var master = new ModbusTcpMaster(holdingSession, new ModbusTcpOptions());
        ushort[] holding = await master.ReadHoldingRegistersChunkedAsync(100, totalCount);
        Assert.Equal(expectedChunks.Length, holdingRequests.Count);
        Assert.Equal(expectedChunks, holdingRequests.Select(x => (int)x.Qty).ToArray());
        Assert.Equal(totalCount, holding.Length);
        for (int i = 0; i < totalCount; i++)
        {
            Assert.Equal((ushort)(100 + i), holding[i]);
        }

        holdingRequests.Clear();
        ushort[] input = await master.ReadInputRegistersChunkedAsync(200, totalCount);
        Assert.Equal(expectedChunks.Length, holdingRequests.Count);
        Assert.Equal(totalCount, input.Length);
        Assert.Equal((ushort)200, input[0]);
        Assert.Equal((ushort)(200 + totalCount - 1), input[^1]);
    }

    [Theory]
    [InlineData(123, new[] { 123 })]
    [InlineData(124, new[] { 123, 1 })]
    [InlineData(247, new[] { 123, 123, 1 })]
    public async Task WriteMultipleRegistersChunked_SplitsAt123Boundary(int totalCount, int[] expectedChunks)
    {
        var writeRequests = new List<(ushort Addr, ushort Qty)>();
        var session = new ReplySession(r =>
        {
            ushort addr = BinaryPrimitives.ReadUInt16BigEndian(r.Payload.Span[..2]);
            ushort qty = BinaryPrimitives.ReadUInt16BigEndian(r.Payload.Span[2..4]);
            writeRequests.Add((addr, qty));
            return new(r.TransactionId, r.UnitId, r.FunctionCode, r.Payload[..4]);
        });

        await using var master = new ModbusTcpMaster(session, new ModbusTcpOptions());
        ushort[] values = Enumerable.Range(1, totalCount).Select(i => (ushort)i).ToArray();
        await master.WriteMultipleRegistersChunkedAsync(50, values);

        Assert.Equal(expectedChunks, writeRequests.Select(x => (int)x.Qty).ToArray());
        Assert.Equal((ushort)50, writeRequests[0].Addr);
        if (expectedChunks.Length > 1)
        {
            Assert.Equal((ushort)(50 + 123), writeRequests[1].Addr);
        }
    }

    [Fact]
    public async Task ReadHoldingRegistersTyped_DecodesNumericPrimitivesAndChunks()
    {
        var registers = new ushort[130];
        PlcRegisterConverter.WriteSingle(12.5f, registers.AsSpan(0, 2), PlcDataOrder.WordSwap);
        PlcRegisterConverter.WriteSingle(-3.25f, registers.AsSpan(2, 2), PlcDataOrder.WordSwap);

        var session = CreateMemorySession(registers);
        await using var master = new ModbusTcpMaster(session, new ModbusTcpOptions());

        var floats = new float[2];
        await master.ReadHoldingRegistersAsync<float>(0, floats, PlcDataOrder.WordSwap);
        Assert.Equal([12.5f, -3.25f], floats);

        for (int i = 0; i < registers.Length; i++)
        {
            registers[i] = (ushort)(i + 1);
        }

        var rawWords = new ushort[130];
        await master.ReadHoldingRegistersAsync<ushort>(0, rawWords);
        Assert.Equal(registers, rawWords);
    }

    [Fact]
    public async Task ReadHoldingRegistersTyped_SupportsInt64AndCustomStruct()
    {
        var registers = new ushort[] { 0x0102, 0x0304, 0x0506, 0x0708 };
        await using var master = new ModbusTcpMaster(CreateMemorySession(registers), new ModbusTcpOptions());

        var longs = new long[1];
        await master.ReadHoldingRegistersAsync<long>(0, longs, PlcDataOrder.BigEndian);
        Assert.Equal(0x0102030405060708L, longs[0]);

        var pairs = new PairStruct[1];
        await master.ReadHoldingRegistersAsync<PairStruct>(0, pairs, PlcDataOrder.BigEndian);
        Assert.Equal((ushort)0x0102, pairs[0].First);
        Assert.Equal((ushort)0x0304, pairs[0].Second);
    }

    [Fact]
    public async Task RtuMaster_SupportsFc22AndFc23()
    {
        await using var link = await RtuTestLink.OpenAsync();
        var fc22 = link.Master.MaskWriteRegisterAsync(5, 0x00FF, 0x0A00);
        byte[] req22 = await link.ReadRequestAsync();
        Assert.Equal((byte)22, req22[1]);
        await link.RespondAsync([1, 22, 0, 5, 0x00, 0xFF, 0x0A, 0x00]);
        await fc22;

        var fc23 = link.Master.ReadWriteMultipleRegistersAsync(1, 2, 10, new ushort[] { 0x1234 });
        byte[] req23 = await link.ReadRequestAsync();
        Assert.Equal((byte)23, req23[1]);
        await link.RespondAsync([1, 23, 4, 0x00, 0x0A, 0x00, 0x14]);
        Assert.Equal(new ushort[] { 10, 20 }, await fc23);
    }

    private static ReplySession CreateMemorySession(ushort[] memory) => new(r =>
    {
        ushort addr = BinaryPrimitives.ReadUInt16BigEndian(r.Payload.Span[..2]);
        ushort qty = BinaryPrimitives.ReadUInt16BigEndian(r.Payload.Span[2..4]);
        byte[] payload = new byte[1 + qty * 2];
        payload[0] = (byte)(qty * 2);
        for (int i = 0; i < qty; i++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(1 + i * 2, 2), memory[addr + i]);
        }
        return new(r.TransactionId, r.UnitId, r.FunctionCode, payload);
    });

    private struct PairStruct
    {
        public ushort First { get; set; }
        public ushort Second { get; set; }
    }
}
