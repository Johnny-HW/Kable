namespace Kable.Modbus.Tests.Protocol;

using System.Buffers.Binary;
using Common.Testing.Traits;
using Kable.Modbus.Data;
using Kable.Modbus.Messages;
using Kable.Modbus.Rtu;
using Kable.Modbus.Tests.Coils;
using Kable.Modbus.Tests.Rtu;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class ModbusExtendedMasterTests
{
    [Fact]
    public async Task MaskWriteRegister_ValidEcho_SendsFc22()
    {
        var session = new ReplySession(r => new(r.TransactionId, r.UnitId, r.FunctionCode, r.Payload));
        await using var master = new ModbusTcpMaster(session, new ModbusTcpOptions());
        IModbusExtendedMaster extended = master;

        await extended.MaskWriteRegisterAsync(0x0010, 0x00F2, 0x0025);

        session.Request!.FunctionCode.ShouldBe((byte)22);
        session.Request.Payload.ToArray().ShouldBe(new byte[] { 0x00, 0x10, 0x00, 0xF2, 0x00, 0x25 });
    }

    [Fact]
    public async Task MaskWriteRegister_MismatchedEcho_ThrowsModbusException()
    {
        var session = new ReplySession(r => new(r.TransactionId, r.UnitId, r.FunctionCode, new byte[] { 0, 16, 0, 0, 0, 0 }));
        await using var master = new ModbusTcpMaster(session, new ModbusTcpOptions());

        await Should.ThrowAsync<ModbusException>(() => master.MaskWriteRegisterAsync(0x0010, 0x00F2, 0x0025));
    }

    [Fact]
    public async Task ReadWriteMultipleRegisters_Fc23_ValidatesPayloadAndLimits()
    {
        var session = new ReplySession(r => new(r.TransactionId, r.UnitId, r.FunctionCode, new byte[] { 4, 0x11, 0x22, 0x33, 0x44 }));
        await using var master = new ModbusTcpMaster(session, new ModbusTcpOptions());

        ushort[] read = await master.ReadWriteMultipleRegistersAsync(10, 2, 20, new ushort[] { 0xAAAA, 0xBBBB });

        read.ShouldBe(new ushort[] { 0x1122, 0x3344 });
        session.Request!.FunctionCode.ShouldBe((byte)23);
        session.Request.Payload.ToArray().ShouldBe(
            new byte[] { 0, 10, 0, 2, 0, 20, 0, 2, 4, 0xAA, 0xAA, 0xBB, 0xBB });

        await Should.ThrowAsync<ArgumentOutOfRangeException>(() =>
            master.ReadWriteMultipleRegistersAsync(0, 126, 0, new ushort[] { 1 }));
        await Should.ThrowAsync<ArgumentOutOfRangeException>(() =>
            master.ReadWriteMultipleRegistersAsync(0, 1, 0, new ushort[122]));
        await Should.ThrowAsync<ArgumentOutOfRangeException>(() =>
            master.ReadWriteMultipleRegistersAsync(0, 1, 0, ReadOnlyMemory<ushort>.Empty));
    }

    [Theory]
    [InlineData(124, new[] { 124 })]
    [InlineData(125, new[] { 125 })]
    [InlineData(126, new[] { 125, 1 })]
    [InlineData(251, new[] { 125, 125, 1 })]
    public async Task ReadRegistersChunked_Exceeds125_SplitsAt125Boundary(int totalCount, int[] expectedChunks)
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
        holdingRequests.Count.ShouldBe(expectedChunks.Length);
        holdingRequests.Select(x => (int)x.Qty).ToArray().ShouldBe(expectedChunks);
        holding.Length.ShouldBe(totalCount);
        for (int i = 0; i < totalCount; i++)
        {
            holding[i].ShouldBe((ushort)(100 + i));
        }

        holdingRequests.Clear();
        ushort[] input = await master.ReadInputRegistersChunkedAsync(200, totalCount);
        holdingRequests.Count.ShouldBe(expectedChunks.Length);
        input.Length.ShouldBe(totalCount);
        input[0].ShouldBe((ushort)200);
        input[^1].ShouldBe((ushort)(200 + totalCount - 1));
    }

    [Theory]
    [InlineData(123, new[] { 123 })]
    [InlineData(124, new[] { 123, 1 })]
    [InlineData(247, new[] { 123, 123, 1 })]
    public async Task WriteMultipleRegistersChunked_Exceeds123_SplitsAt123Boundary(int totalCount, int[] expectedChunks)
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

        writeRequests.Select(x => (int)x.Qty).ToArray().ShouldBe(expectedChunks);
        writeRequests[0].Addr.ShouldBe((ushort)50);
        if (expectedChunks.Length > 1)
        {
            writeRequests[1].Addr.ShouldBe((ushort)(50 + 123));
        }
    }

    [Fact]
    public async Task ReadHoldingRegistersTyped_Primitives_DecodesAndChunks()
    {
        var registers = new ushort[130];
        PlcRegisterConverter.WriteSingle(12.5f, registers.AsSpan(0, 2), PlcDataOrder.WordSwap);
        PlcRegisterConverter.WriteSingle(-3.25f, registers.AsSpan(2, 2), PlcDataOrder.WordSwap);

        var session = CreateMemorySession(registers);
        await using var master = new ModbusTcpMaster(session, new ModbusTcpOptions());

        var floats = new float[2];
        await master.ReadHoldingRegistersAsync<float>(0, floats, PlcDataOrder.WordSwap);
        floats.ShouldBe(new[] { 12.5f, -3.25f });

        for (int i = 0; i < registers.Length; i++)
        {
            registers[i] = (ushort)(i + 1);
        }

        var rawWords = new ushort[130];
        await master.ReadHoldingRegistersAsync<ushort>(0, rawWords);
        rawWords.ShouldBe(registers);
    }

    [Fact]
    public async Task ReadHoldingRegistersTyped_Int64AndCustomStruct_DecodesBigEndian()
    {
        var registers = new ushort[] { 0x0102, 0x0304, 0x0506, 0x0708 };
        await using var master = new ModbusTcpMaster(CreateMemorySession(registers), new ModbusTcpOptions());

        var longs = new long[1];
        await master.ReadHoldingRegistersAsync<long>(0, longs, PlcDataOrder.BigEndian);
        longs[0].ShouldBe(0x0102030405060708L);

        var pairs = new PairStruct[1];
        await master.ReadHoldingRegistersAsync<PairStruct>(0, pairs, PlcDataOrder.BigEndian);
        pairs[0].First.ShouldBe((ushort)0x0102);
        pairs[0].Second.ShouldBe((ushort)0x0304);
    }

    [Fact]
    public async Task RtuMaster_Fc22AndFc23_EncodeAndDecodeCorrectly()
    {
        await using var link = await RtuTestLink.OpenAsync();
        var fc22 = link.Master.MaskWriteRegisterAsync(5, 0x00FF, 0x0A00);
        byte[] req22 = await link.ReadRequestAsync();
        req22[1].ShouldBe((byte)22);
        await link.RespondAsync([1, 22, 0, 5, 0x00, 0xFF, 0x0A, 0x00]);
        await fc22;

        var fc23 = link.Master.ReadWriteMultipleRegistersAsync(1, 2, 10, new ushort[] { 0x1234 });
        byte[] req23 = await link.ReadRequestAsync();
        req23[1].ShouldBe((byte)23);
        await link.RespondAsync([1, 23, 4, 0x00, 0x0A, 0x00, 0x14]);
        (await fc23).ShouldBe(new ushort[] { 10, 20 });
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
