namespace Kable.Modbus.Slave;

using System;
using System.Buffers.Binary;
using Kable.Modbus.Messages;

internal static partial class ModbusSlaveRequestHandler
{
    private static ModbusTcpMessage HandleReadRegisters(
        IModbusRegisterStore store,
        ModbusTcpMessage request,
        ReadOnlySpan<byte> payload,
        bool holding)
    {
        if (payload.Length != 4)
        {
            return ExceptionResponse(request, IllegalDataValue);
        }

        ushort start = BinaryPrimitives.ReadUInt16BigEndian(payload[..2]);
        ushort qty = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(2, 2));
        if (qty is < 1 or > 125)
        {
            return ExceptionResponse(request, IllegalDataValue);
        }

        Span<ushort> regs = stackalloc ushort[qty];
        bool ok = holding
            ? store.TryReadHoldingRegisters(start, qty, regs)
            : store.TryReadInputRegisters(start, qty, regs);
        if (!ok)
        {
            return ExceptionResponse(request, IllegalDataAddress);
        }

        return new ModbusTcpMessage(request.TransactionId, request.UnitId, request.FunctionCode, PackRegisters(regs));
    }

    private static ModbusTcpMessage HandleWriteSingleRegister(
        IModbusRegisterStore store,
        ModbusTcpMessage request,
        ReadOnlySpan<byte> payload)
    {
        if (payload.Length != 4)
        {
            return ExceptionResponse(request, IllegalDataValue);
        }

        ushort addr = BinaryPrimitives.ReadUInt16BigEndian(payload[..2]);
        ushort value = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(2, 2));
        if (!store.TryWriteSingleRegister(addr, value))
        {
            return ExceptionResponse(request, IllegalDataAddress);
        }

        return new ModbusTcpMessage(request.TransactionId, request.UnitId, request.FunctionCode, payload.ToArray());
    }

    private static ModbusTcpMessage HandleWriteMultipleRegisters(
        IModbusRegisterStore store,
        ModbusTcpMessage request,
        ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 5)
        {
            return ExceptionResponse(request, IllegalDataValue);
        }

        ushort start = BinaryPrimitives.ReadUInt16BigEndian(payload[..2]);
        ushort qty = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(2, 2));
        byte byteCount = payload[4];
        if (qty is < 1 or > 123 || byteCount != qty * 2 || payload.Length != 5 + byteCount)
        {
            return ExceptionResponse(request, IllegalDataValue);
        }

        Span<ushort> values = stackalloc ushort[qty];
        for (int i = 0; i < qty; i++)
        {
            values[i] = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(5 + (i * 2), 2));
        }

        if (!store.TryWriteMultipleRegisters(start, values))
        {
            return ExceptionResponse(request, IllegalDataAddress);
        }

        return new ModbusTcpMessage(request.TransactionId, request.UnitId, request.FunctionCode, payload[..4].ToArray());
    }

    private static ModbusTcpMessage HandleMaskWriteRegister(
        IModbusRegisterStore store,
        ModbusTcpMessage request,
        ReadOnlySpan<byte> payload)
    {
        if (payload.Length != 6)
        {
            return ExceptionResponse(request, IllegalDataValue);
        }

        ushort addr = BinaryPrimitives.ReadUInt16BigEndian(payload[..2]);
        ushort andMask = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(2, 2));
        ushort orMask = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(4, 2));
        if (!store.TryMaskWriteRegister(addr, andMask, orMask))
        {
            return ExceptionResponse(request, IllegalDataAddress);
        }

        return new ModbusTcpMessage(request.TransactionId, request.UnitId, request.FunctionCode, payload.ToArray());
    }

    private static ModbusTcpMessage HandleReadWriteMultipleRegisters(
        IModbusRegisterStore store,
        ModbusTcpMessage request,
        ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 9)
        {
            return ExceptionResponse(request, IllegalDataValue);
        }

        ushort readStart = BinaryPrimitives.ReadUInt16BigEndian(payload[..2]);
        ushort readQty = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(2, 2));
        ushort writeStart = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(4, 2));
        ushort writeQty = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(6, 2));
        byte writeByteCount = payload[8];
        if (readQty is < 1 or > 125 || writeQty is < 1 or > 121 ||
            writeByteCount != writeQty * 2 || payload.Length != 9 + writeByteCount)
        {
            return ExceptionResponse(request, IllegalDataValue);
        }

        Span<ushort> writeValues = stackalloc ushort[writeQty];
        for (int i = 0; i < writeQty; i++)
        {
            writeValues[i] = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(9 + (i * 2), 2));
        }

        Span<ushort> readValues = stackalloc ushort[readQty];
        if (!store.TryReadWriteMultipleRegisters(readStart, readQty, readValues, writeStart, writeValues))
        {
            return ExceptionResponse(request, IllegalDataAddress);
        }

        return new ModbusTcpMessage(request.TransactionId, request.UnitId, request.FunctionCode, PackRegisters(readValues));
    }

    private static byte[] PackRegisters(ReadOnlySpan<ushort> regs)
    {
        byte[] resp = new byte[1 + (regs.Length * 2)];
        resp[0] = (byte)(regs.Length * 2);
        for (int i = 0; i < regs.Length; i++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(resp.AsSpan(1 + (i * 2), 2), regs[i]);
        }

        return resp;
    }
}
