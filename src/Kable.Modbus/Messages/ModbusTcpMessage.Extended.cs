namespace Kable.Modbus.Messages;

using System;
using System.Buffers.Binary;
using Kable.Modbus.Protocol;

public sealed partial class ModbusTcpMessage
{
    /// <summary>FC22 (0x16) Mask Write Register request factory.</summary>
    public static ModbusTcpMessage CreateMaskWriteRegister(
        ushort transactionId,
        byte unitId,
        ushort address,
        ushort andMask,
        ushort orMask)
    {
        byte[] payload = new byte[6];
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(0, 2), address);
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(2, 2), andMask);
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(4, 2), orMask);
        return new ModbusTcpMessage(transactionId, unitId, 0x16, payload);
    }

    /// <summary>FC23 (0x17) Read/Write Multiple Registers request factory.</summary>
    public static ModbusTcpMessage CreateReadWriteMultipleRegisters(
        ushort transactionId,
        byte unitId,
        ushort readStartAddress,
        ushort readCount,
        ushort writeStartAddress,
        ReadOnlySpan<ushort> writeValues)
    {
        ModbusValidation.Range(readStartAddress, readCount, 125);
        ModbusValidation.Range(writeStartAddress, writeValues.Length, 121);

        int writeByteCount = writeValues.Length * 2;
        byte[] payload = new byte[9 + writeByteCount];
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(0, 2), readStartAddress);
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(2, 2), readCount);
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(4, 2), writeStartAddress);
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(6, 2), (ushort)writeValues.Length);
        payload[8] = (byte)writeByteCount;

        for (int i = 0; i < writeValues.Length; i++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(9 + (i * 2), 2), writeValues[i]);
        }

        return new ModbusTcpMessage(transactionId, unitId, 0x17, payload);
    }
}
