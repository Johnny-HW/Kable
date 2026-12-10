namespace Kable.Modbus;

using System;
using System.Threading;
using System.Threading.Tasks;
using Kable.Modbus.Data;

/// <summary>Extended Modbus capabilities (FC22, FC23, boundary chunking, and low-allocation typed reads).</summary>
public interface IModbusExtendedMaster : IModbusCoilMaster
{
    Task MaskWriteRegisterAsync(
        ushort address,
        ushort andMask,
        ushort orMask,
        byte? unitId = null,
        CancellationToken ct = default);

    Task<ushort[]> ReadWriteMultipleRegistersAsync(
        ushort readStartAddress,
        ushort readCount,
        ushort writeStartAddress,
        ReadOnlyMemory<ushort> writeValues,
        byte? unitId = null,
        CancellationToken ct = default);

    Task<ushort[]> ReadHoldingRegistersChunkedAsync(
        ushort startAddress,
        int count,
        byte? unitId = null,
        CancellationToken ct = default);

    Task<ushort[]> ReadInputRegistersChunkedAsync(
        ushort startAddress,
        int count,
        byte? unitId = null,
        CancellationToken ct = default);

    Task WriteMultipleRegistersChunkedAsync(
        ushort startAddress,
        ReadOnlyMemory<ushort> values,
        byte? unitId = null,
        CancellationToken ct = default);

    Task ReadHoldingRegistersAsync<T>(
        ushort startAddress,
        Memory<T> destination,
        PlcDataOrder order = PlcDataOrder.BigEndian,
        byte? unitId = null,
        CancellationToken ct = default)
        where T : unmanaged;
}
