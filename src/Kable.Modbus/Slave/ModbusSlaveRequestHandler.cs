namespace Kable.Modbus.Slave;

using System;
using System.Buffers.Binary;
using Kable.Modbus.Messages;

internal static partial class ModbusSlaveRequestHandler
{
    private const byte IllegalFunction = 0x01;
    private const byte IllegalDataAddress = 0x02;
    private const byte IllegalDataValue = 0x03;

    internal static ModbusTcpMessage Process(IModbusRegisterStore store, ModbusTcpMessage request)
    {
        ReadOnlySpan<byte> payload = request.Payload.Span;
        return request.FunctionCode switch
        {
            0x01 => HandleReadBits(store, request, payload, coils: true),
            0x02 => HandleReadBits(store, request, payload, coils: false),
            0x03 => HandleReadRegisters(store, request, payload, holding: true),
            0x04 => HandleReadRegisters(store, request, payload, holding: false),
            0x05 => HandleWriteSingleCoil(store, request, payload),
            0x06 => HandleWriteSingleRegister(store, request, payload),
            0x0F => HandleWriteMultipleCoils(store, request, payload),
            0x10 => HandleWriteMultipleRegisters(store, request, payload),
            0x16 => HandleMaskWriteRegister(store, request, payload),
            0x17 => HandleReadWriteMultipleRegisters(store, request, payload),
            _ => ExceptionResponse(request, IllegalFunction)
        };
    }

    private static ModbusTcpMessage HandleReadBits(
        IModbusRegisterStore store,
        ModbusTcpMessage request,
        ReadOnlySpan<byte> payload,
        bool coils)
    {
        if (payload.Length != 4)
        {
            return ExceptionResponse(request, IllegalDataValue);
        }

        ushort start = BinaryPrimitives.ReadUInt16BigEndian(payload[..2]);
        ushort qty = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(2, 2));
        if (qty is < 1 or > 2000)
        {
            return ExceptionResponse(request, IllegalDataValue);
        }

        Span<bool> bits = qty <= 256 ? stackalloc bool[qty] : new bool[qty];
        bool ok = coils
            ? store.TryReadCoils(start, qty, bits)
            : store.TryReadDiscreteInputs(start, qty, bits);
        if (!ok)
        {
            return ExceptionResponse(request, IllegalDataAddress);
        }

        int byteCount = (qty + 7) / 8;
        byte[] resp = new byte[1 + byteCount];
        resp[0] = (byte)byteCount;
        for (int i = 0; i < qty; i++)
        {
            if (bits[i])
            {
                resp[1 + (i / 8)] |= (byte)(1 << (i % 8));
            }
        }

        return new ModbusTcpMessage(request.TransactionId, request.UnitId, request.FunctionCode, resp);
    }

    private static ModbusTcpMessage HandleWriteSingleCoil(
        IModbusRegisterStore store,
        ModbusTcpMessage request,
        ReadOnlySpan<byte> payload)
    {
        if (payload.Length != 4)
        {
            return ExceptionResponse(request, IllegalDataValue);
        }

        ushort addr = BinaryPrimitives.ReadUInt16BigEndian(payload[..2]);
        ushort raw = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(2, 2));
        if (raw is not (0x0000 or 0xFF00))
        {
            return ExceptionResponse(request, IllegalDataValue);
        }

        if (!store.TryWriteSingleCoil(addr, raw == 0xFF00))
        {
            return ExceptionResponse(request, IllegalDataAddress);
        }

        return new ModbusTcpMessage(request.TransactionId, request.UnitId, request.FunctionCode, payload.ToArray());
    }

    private static ModbusTcpMessage HandleWriteMultipleCoils(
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
        if (qty is < 1 or > 1968 || byteCount != (qty + 7) / 8 || payload.Length != 5 + byteCount)
        {
            return ExceptionResponse(request, IllegalDataValue);
        }

        Span<bool> bits = qty <= 256 ? stackalloc bool[qty] : new bool[qty];
        for (int i = 0; i < qty; i++)
        {
            bits[i] = (payload[5 + (i / 8)] & (1 << (i % 8))) != 0;
        }

        if (!store.TryWriteMultipleCoils(start, bits))
        {
            return ExceptionResponse(request, IllegalDataAddress);
        }

        return new ModbusTcpMessage(request.TransactionId, request.UnitId, request.FunctionCode, payload[..4].ToArray());
    }

    private static ModbusTcpMessage ExceptionResponse(ModbusTcpMessage request, byte exceptionCode) =>
        new(request.TransactionId, request.UnitId, (byte)(request.FunctionCode | 0x80), new[] { exceptionCode });
}
