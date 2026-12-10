namespace Kable.Modbus;

using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Threading;
using System.Threading.Tasks;
using Kable.Modbus.Data;
using Kable.Modbus.Messages;
using Kable.Modbus.Protocol;

public sealed partial class ModbusTcpMaster : IModbusExtendedMaster
{
    private const int MaxReadRegisters = 125;
    private const int MaxWriteRegisters = 123;

    public async Task MaskWriteRegisterAsync(
        ushort address,
        ushort andMask,
        ushort orMask,
        byte? unitId = null,
        CancellationToken ct = default)
    {
        var session = RequireSession();
        ushort transId = GetNextTransactionId();
        byte targetUnit = unitId ?? DefaultUnitId;
        var request = ModbusTcpMessage.CreateMaskWriteRegister(transId, targetUnit, address, andMask, orMask);

        var response = await session.RequestAsync<ModbusTcpMessage>(request, DefaultTimeout, ct).ConfigureAwait(false);

        ModbusValidation.Response(request, response);
        if (response.Payload.Length != 6 || !response.Payload.Span.SequenceEqual(request.Payload.Span))
        {
            throw new ModbusException("Modbus mask write acknowledgement does not match the request.");
        }
    }

    public async Task<ushort[]> ReadWriteMultipleRegistersAsync(
        ushort readStartAddress,
        ushort readCount,
        ushort writeStartAddress,
        ReadOnlyMemory<ushort> writeValues,
        byte? unitId = null,
        CancellationToken ct = default)
    {
        ModbusValidation.Range(readStartAddress, readCount, MaxReadRegisters);
        ModbusValidation.Range(writeStartAddress, writeValues.Length, 121);
        var session = RequireSession();
        ushort transId = GetNextTransactionId();
        byte targetUnit = unitId ?? DefaultUnitId;
        var request = ModbusTcpMessage.CreateReadWriteMultipleRegisters(
            transId,
            targetUnit,
            readStartAddress,
            readCount,
            writeStartAddress,
            writeValues.Span);

        var response = await session.RequestAsync<ModbusTcpMessage>(request, DefaultTimeout, ct).ConfigureAwait(false);

        ModbusValidation.Response(request, response);
        var span = response.Payload.Span;
        ValidateReadPayload(span, readCount * 2);

        var result = new ushort[readCount];
        for (int i = 0; i < readCount; i++)
        {
            result[i] = BinaryPrimitives.ReadUInt16BigEndian(span.Slice(1 + (i * 2), 2));
        }

        return result;
    }

    public Task<ushort[]> ReadHoldingRegistersChunkedAsync(
        ushort startAddress,
        int count,
        byte? unitId = null,
        CancellationToken ct = default) =>
        ReadRegistersChunkedCoreAsync(0x03, startAddress, count, unitId, ct);

    public Task<ushort[]> ReadInputRegistersChunkedAsync(
        ushort startAddress,
        int count,
        byte? unitId = null,
        CancellationToken ct = default) =>
        ReadRegistersChunkedCoreAsync(0x04, startAddress, count, unitId, ct);

    public async Task WriteMultipleRegistersChunkedAsync(
        ushort startAddress,
        ReadOnlyMemory<ushort> values,
        byte? unitId = null,
        CancellationToken ct = default)
    {
        ValidateChunkRange(startAddress, values.Length);
        var session = RequireSession();
        byte targetUnit = unitId ?? DefaultUnitId;

        int offset = 0;
        while (offset < values.Length)
        {
            int chunkCount = Math.Min(MaxWriteRegisters, values.Length - offset);
            ushort chunkAddress = (ushort)(startAddress + offset);
            var request = ModbusTcpMessage.CreateWriteMultipleRegisters(
                GetNextTransactionId(),
                targetUnit,
                chunkAddress,
                values.Span.Slice(offset, chunkCount));

            var response = await session.RequestAsync<ModbusTcpMessage>(request, DefaultTimeout, ct).ConfigureAwait(false);
            ModbusValidation.Response(request, response);
            ModbusValidation.WriteEcho(request, response);
            offset += chunkCount;
        }
    }

    public async Task ReadHoldingRegistersAsync<T>(
        ushort startAddress,
        Memory<T> destination,
        PlcDataOrder order = PlcDataOrder.BigEndian,
        byte? unitId = null,
        CancellationToken ct = default)
        where T : unmanaged
    {
        if (!Enum.IsDefined(order))
        {
            throw new ArgumentOutOfRangeException(nameof(order), order, "Unsupported PLC data order.");
        }

        if (destination.IsEmpty)
        {
            return;
        }

        int totalRegs = ModbusTypedRegisterReader.GetTotalRegisterCount<T>(destination.Length);
        ValidateChunkRange(startAddress, totalRegs);

        if (typeof(T) == typeof(byte) || typeof(T) == typeof(sbyte))
        {
            await ReadByteElementsAsync(startAddress, destination, order, unitId, ct).ConfigureAwait(false);
            return;
        }

        int regsPerElement = ModbusTypedRegisterReader.GetRegistersPerElement<T>();
        if (regsPerElement > MaxReadRegisters)
        {
            throw new NotSupportedException($"Type '{typeof(T).Name}' exceeds the maximum single Modbus register block (125 registers).");
        }

        int maxElemsPerChunk = MaxReadRegisters / regsPerElement;
        int scratchSize = Math.Min(totalRegs, maxElemsPerChunk * regsPerElement);
        ushort[] scratch = ArrayPool<ushort>.Shared.Rent(scratchSize);
        try
        {
            int elemOffset = 0;
            int regOffset = 0;
            while (elemOffset < destination.Length)
            {
                int chunkElems = Math.Min(maxElemsPerChunk, destination.Length - elemOffset);
                int chunkRegs = chunkElems * regsPerElement;
                await ReadRegistersIntoAsync(
                    0x03,
                    (ushort)(startAddress + regOffset),
                    scratch.AsMemory(0, chunkRegs),
                    unitId,
                    ct).ConfigureAwait(false);

                ModbusTypedRegisterReader.DecodeChunk(
                    scratch.AsSpan(0, chunkRegs),
                    destination.Span.Slice(elemOffset, chunkElems),
                    order);

                elemOffset += chunkElems;
                regOffset += chunkRegs;
            }
        }
        finally
        {
            ArrayPool<ushort>.Shared.Return(scratch);
        }
    }
}
