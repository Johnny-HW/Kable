namespace Kable.Modbus;

using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Threading;
using System.Threading.Tasks;
using Kable.Modbus.Data;
using Kable.Modbus.Messages;
using Kable.Modbus.Protocol;

public sealed partial class ModbusTcpMaster
{
    private async Task ReadByteElementsAsync<T>(
        ushort startAddress,
        Memory<T> destination,
        PlcDataOrder order,
        byte? unitId,
        CancellationToken ct)
        where T : unmanaged
    {
        int totalBytes = destination.Length;
        int totalRegs = (totalBytes + 1) / 2;
        ushort[] scratch = ArrayPool<ushort>.Shared.Rent(Math.Min(totalRegs, MaxReadRegisters));
        try
        {
            int byteOffset = 0;
            int regOffset = 0;
            while (byteOffset < totalBytes)
            {
                int remainingBytes = totalBytes - byteOffset;
                int chunkBytes = Math.Min(MaxReadRegisters * 2, remainingBytes);
                int chunkRegs = (chunkBytes + 1) / 2;
                await ReadRegistersIntoAsync(
                    0x03,
                    (ushort)(startAddress + regOffset),
                    scratch.AsMemory(0, chunkRegs),
                    unitId,
                    ct).ConfigureAwait(false);

                ModbusTypedRegisterReader.DecodeChunk(
                    scratch.AsSpan(0, chunkRegs),
                    destination.Span.Slice(byteOffset, chunkBytes),
                    order);

                byteOffset += chunkBytes;
                regOffset += chunkRegs;
            }
        }
        finally
        {
            ArrayPool<ushort>.Shared.Return(scratch);
        }
    }

    private async Task<ushort[]> ReadRegistersChunkedCoreAsync(
        byte functionCode,
        ushort startAddress,
        int count,
        byte? unitId,
        CancellationToken ct)
    {
        ValidateChunkRange(startAddress, count);
        var result = new ushort[count];
        await ReadRegistersIntoAsync(functionCode, startAddress, result.AsMemory(), unitId, ct).ConfigureAwait(false);
        return result;
    }

    private async Task ReadRegistersIntoAsync(
        byte functionCode,
        ushort startAddress,
        Memory<ushort> destination,
        byte? unitId,
        CancellationToken ct)
    {
        var session = RequireSession();
        byte targetUnit = unitId ?? DefaultUnitId;

        int offset = 0;
        while (offset < destination.Length)
        {
            ushort chunkCount = (ushort)Math.Min(MaxReadRegisters, destination.Length - offset);
            ushort chunkAddress = (ushort)(startAddress + offset);
            var request = ModbusTcpMessage.CreateReadRegisters(
                GetNextTransactionId(),
                targetUnit,
                functionCode,
                chunkAddress,
                chunkCount);

            var response = await session.RequestAsync<ModbusTcpMessage>(request, DefaultTimeout, ct).ConfigureAwait(false);
            ModbusValidation.Response(request, response);
            var span = response.Payload.Span;
            ValidateReadPayload(span, chunkCount * 2);

            Span<ushort> targetSpan = destination.Span.Slice(offset, chunkCount);
            for (int i = 0; i < chunkCount; i++)
            {
                targetSpan[i] = BinaryPrimitives.ReadUInt16BigEndian(span.Slice(1 + (i * 2), 2));
            }

            offset += chunkCount;
        }
    }

    private static void ValidateChunkRange(ushort startAddress, int count)
    {
        if (count < 1 || (long)startAddress + count > 65536)
        {
            throw new ArgumentOutOfRangeException(nameof(count), count, "Invalid Modbus quantity or address range.");
        }
    }
}
