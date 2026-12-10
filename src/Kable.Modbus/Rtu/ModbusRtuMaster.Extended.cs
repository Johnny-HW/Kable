namespace Kable.Modbus.Rtu;

using System;
using System.Threading;
using System.Threading.Tasks;
using Kable.Modbus.Data;
using Kable.Modbus.Messages;

public sealed partial class ModbusRtuMaster : IModbusExtendedMaster
{
    public Task MaskWriteRegisterAsync(
        ushort address,
        ushort andMask,
        ushort orMask,
        byte? unitId = null,
        CancellationToken ct = default)
    {
        byte targetUnit = unitId ?? DefaultUnitId;
        if (targetUnit == 0)
        {
            return SendBroadcastAsync(ModbusTcpMessage.CreateMaskWriteRegister(0, 0, address, andMask, orMask), ct);
        }

        return _operations.MaskWriteRegisterAsync(address, andMask, orMask, unitId, ct);
    }

    public Task<ushort[]> ReadWriteMultipleRegistersAsync(
        ushort readStartAddress,
        ushort readCount,
        ushort writeStartAddress,
        ReadOnlyMemory<ushort> writeValues,
        byte? unitId = null,
        CancellationToken ct = default) =>
        _operations.ReadWriteMultipleRegistersAsync(
            readStartAddress,
            readCount,
            writeStartAddress,
            writeValues,
            unitId,
            ct);

    public Task<ushort[]> ReadHoldingRegistersChunkedAsync(
        ushort startAddress,
        int count,
        byte? unitId = null,
        CancellationToken ct = default) =>
        _operations.ReadHoldingRegistersChunkedAsync(startAddress, count, unitId, ct);

    public Task<ushort[]> ReadInputRegistersChunkedAsync(
        ushort startAddress,
        int count,
        byte? unitId = null,
        CancellationToken ct = default) =>
        _operations.ReadInputRegistersChunkedAsync(startAddress, count, unitId, ct);

    public async Task WriteMultipleRegistersChunkedAsync(
        ushort startAddress,
        ReadOnlyMemory<ushort> values,
        byte? unitId = null,
        CancellationToken ct = default)
    {
        byte targetUnit = unitId ?? DefaultUnitId;
        if (targetUnit != 0)
        {
            await _operations.WriteMultipleRegistersChunkedAsync(startAddress, values, unitId, ct).ConfigureAwait(false);
            return;
        }

        if (values.Length < 1 || (long)startAddress + values.Length > 65536)
        {
            throw new ArgumentOutOfRangeException(nameof(values), "Invalid Modbus quantity or address range.");
        }

        int offset = 0;
        while (offset < values.Length)
        {
            int chunkCount = Math.Min(123, values.Length - offset);
            var request = ModbusTcpMessage.CreateWriteMultipleRegisters(
                0,
                0,
                (ushort)(startAddress + offset),
                values.Span.Slice(offset, chunkCount));
            await SendBroadcastAsync(request, ct).ConfigureAwait(false);
            offset += chunkCount;
        }
    }

    public Task ReadHoldingRegistersAsync<T>(
        ushort startAddress,
        Memory<T> destination,
        PlcDataOrder order = PlcDataOrder.BigEndian,
        byte? unitId = null,
        CancellationToken ct = default)
        where T : unmanaged =>
        _operations.ReadHoldingRegistersAsync(startAddress, destination, order, unitId, ct);
}
