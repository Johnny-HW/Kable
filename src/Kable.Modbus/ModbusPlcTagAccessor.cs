namespace Kable.Modbus;

using System;
using System.Threading;
using System.Threading.Tasks;
using Kable.Core.Plc;
using Kable.Exceptions;
using ModbusOrder = Kable.Modbus.Data.PlcDataOrder;

/// <summary>Non-throwing <see cref="IPlcTagAccessor"/> adapter supporting HR, IR, C, and DI addresses.</summary>
public sealed partial class ModbusPlcTagAccessor : IPlcTagAccessor
{
    private enum TagArea { HoldingRegister, InputRegister, Coil, DiscreteInput }

    private readonly IModbusMaster _master;
    private readonly byte? _unitId;
    private readonly ModbusOrder _order;

    public ModbusPlcTagAccessor(
        IModbusMaster master,
        byte? unitId = null,
        ModbusOrder defaultOrder = ModbusOrder.BigEndian)
    {
        _master = master ?? throw new ArgumentNullException(nameof(master));
        if (!Enum.IsDefined(defaultOrder))
        {
            throw new ArgumentOutOfRangeException(nameof(defaultOrder), defaultOrder, "Unsupported PLC data order.");
        }

        _unitId = unitId;
        _order = defaultOrder;
    }

    public async Task<PlcReadResult<T>> TryReadAsync<T>(string address, CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested)
        {
            return PlcReadResult<T>.Fail("CANCELED", "Operation canceled.");
        }

        if (!TryParseAddress(address, out TagArea area, out ushort modbusAddr, out string error))
        {
            return PlcReadResult<T>.Fail("INVALID_ADDRESS", error);
        }

        try
        {
            if (area is TagArea.Coil or TagArea.DiscreteInput)
            {
                bool bit = await ReadSingleBitAsync(area, modbusAddr, ct).ConfigureAwait(false);
                return ConvertBitResult<T>(bit);
            }

            return await ReadRegisterValueAsync<T>(area, modbusAddr, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return MapFailure<T>(ex);
        }
    }

    public async Task<PlcReadResult<byte[]>> TryReadBytesAsync(string address, int length, CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested)
        {
            return PlcReadResult<byte[]>.Fail("CANCELED", "Operation canceled.");
        }

        if (!TryParseAddress(address, out TagArea area, out ushort modbusAddr, out string error))
        {
            return PlcReadResult<byte[]>.Fail("INVALID_ADDRESS", error);
        }

        if (length < 0)
        {
            return PlcReadResult<byte[]>.Fail("INVALID_LENGTH", "Length cannot be negative.");
        }

        if (length == 0)
        {
            return PlcReadResult<byte[]>.Ok([]);
        }

        try
        {
            if (area is TagArea.Coil or TagArea.DiscreteInput)
            {
                return await ReadBitBytesAsync(area, modbusAddr, length, ct).ConfigureAwait(false);
            }

            int regCount = (length + 1) / 2;
            ushort[] regs = await ReadRegistersAsync(area, modbusAddr, regCount, ct).ConfigureAwait(false);
            return PlcReadResult<byte[]>.Ok(UnpackRegisterBytes(regs, length));
        }
        catch (Exception ex)
        {
            return MapFailure<byte[]>(ex);
        }
    }

    public async Task<PlcReadResult<bool>> TryWriteAsync<T>(string address, T value, CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested)
        {
            return PlcReadResult<bool>.Fail("CANCELED", "Operation canceled.");
        }

        if (!TryParseAddress(address, out TagArea area, out ushort modbusAddr, out string error))
        {
            return PlcReadResult<bool>.Fail("INVALID_ADDRESS", error);
        }

        if (area is TagArea.InputRegister or TagArea.DiscreteInput)
        {
            return PlcReadResult<bool>.Fail("READ_ONLY", $"Modbus area '{address}' is read-only.");
        }

        try
        {
            if (area == TagArea.Coil)
            {
                if (!TryToBool(value, out bool bit))
                {
                    return PlcReadResult<bool>.Fail("UNSUPPORTED_TYPE", $"Cannot write '{typeof(T).Name}' to a coil.");
                }

                await _master.WriteSingleCoilAsync(modbusAddr, bit, _unitId, ct).ConfigureAwait(false);
                return PlcReadResult<bool>.Ok(true);
            }

            return await WriteRegisterValueAsync(modbusAddr, value, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return MapFailure<bool>(ex);
        }
    }

    private async Task<bool> ReadSingleBitAsync(TagArea area, ushort addr, CancellationToken ct)
    {
        bool[] bits = area == TagArea.Coil
            ? await ReadCoilsCoreAsync(addr, 1, ct).ConfigureAwait(false)
            : await _master.ReadDiscreteInputsAsync(addr, 1, _unitId, ct).ConfigureAwait(false);
        return bits[0];
    }

    private async Task<PlcReadResult<byte[]>> ReadBitBytesAsync(TagArea area, ushort addr, int length, CancellationToken ct)
    {
        if (length > 2000)
        {
            return PlcReadResult<byte[]>.Fail("INVALID_LENGTH", "Bit read length exceeds 2000.");
        }

        bool[] bits = area == TagArea.Coil
            ? await ReadCoilsCoreAsync(addr, (ushort)length, ct).ConfigureAwait(false)
            : await _master.ReadDiscreteInputsAsync(addr, (ushort)length, _unitId, ct).ConfigureAwait(false);

        byte[] result = new byte[length];
        for (int i = 0; i < length; i++)
        {
            result[i] = bits[i] ? (byte)1 : (byte)0;
        }
        return PlcReadResult<byte[]>.Ok(result);
    }

    private Task<bool[]> ReadCoilsCoreAsync(ushort addr, ushort count, CancellationToken ct)
    {
        if (_master is IModbusCoilMaster coilMaster)
        {
            return coilMaster.ReadCoilsAsync(addr, count, _unitId, ct);
        }

        throw new NotSupportedException("The configured Modbus master does not implement IModbusCoilMaster.");
    }

    private Task<ushort[]> ReadRegistersAsync(TagArea area, ushort addr, int count, CancellationToken ct)
    {
        if (count > 125 && _master is IModbusExtendedMaster extended)
        {
            return area == TagArea.HoldingRegister
                ? extended.ReadHoldingRegistersChunkedAsync(addr, count, _unitId, ct)
                : extended.ReadInputRegistersChunkedAsync(addr, count, _unitId, ct);
        }

        ushort qty = checked((ushort)count);
        return area == TagArea.HoldingRegister
            ? _master.ReadHoldingRegistersAsync(addr, qty, _unitId, ct)
            : _master.ReadInputRegistersAsync(addr, qty, _unitId, ct);
    }

    private static PlcReadResult<T> MapFailure<T>(Exception ex) => ex switch
    {
        ModbusException mex => PlcReadResult<T>.Fail(
            mex.ExceptionCode is { } code ? $"MODBUS_0x{code:X2}" : "MODBUS_ERROR",
            mex.Message,
            mex),
        DeviceTimeoutException tex => PlcReadResult<T>.Fail("TIMEOUT", tex.Message, tex),
        DeviceDisconnectedException dex => PlcReadResult<T>.Fail("DISCONNECTED", dex.Message, dex),
        OperationCanceledException oex => PlcReadResult<T>.Fail("CANCELED", oex.Message, oex),
        ArgumentException aex => PlcReadResult<T>.Fail("INVALID_ARGUMENT", aex.Message, aex),
        _ => PlcReadResult<T>.Fail("ERROR", ex.Message, ex)
    };
}
