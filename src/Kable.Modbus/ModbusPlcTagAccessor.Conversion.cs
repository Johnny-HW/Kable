namespace Kable.Modbus;

using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Kable.Core.Plc;
using Kable.Modbus.Data;
using ModbusOrder = Kable.Modbus.Data.PlcDataOrder;
using PlcRegisterConverter = Kable.Modbus.Data.PlcRegisterConverter;

public sealed partial class ModbusPlcTagAccessor
{
    private async Task<PlcReadResult<T>> ReadRegisterValueAsync<T>(TagArea area, ushort addr, CancellationToken ct)
    {
        int regCount = typeof(T) switch
        {
            var t when t == typeof(bool) || t == typeof(byte) || t == typeof(sbyte) || t == typeof(ushort) || t == typeof(short) => 1,
            var t when t == typeof(uint) || t == typeof(int) || t == typeof(float) => 2,
            var t when t == typeof(ulong) || t == typeof(long) || t == typeof(double) => 4,
            _ => 0
        };

        if (regCount == 0)
        {
            return PlcReadResult<T>.Fail("UNSUPPORTED_TYPE", $"Type '{typeof(T).Name}' is not supported.");
        }

        ushort[] regs = await ReadRegistersAsync(area, addr, regCount, ct).ConfigureAwait(false);
        bool swap = _order is ModbusOrder.ByteSwap or ModbusOrder.LittleEndian;
        ushort firstWord = swap ? ModbusTypedRegisterReader.SwapBytes(regs[0]) : regs[0];

        object converted = typeof(T) switch
        {
            var t when t == typeof(bool) => firstWord != 0,
            var t when t == typeof(byte) => (byte)firstWord,
            var t when t == typeof(sbyte) => unchecked((sbyte)(byte)firstWord),
            var t when t == typeof(ushort) => firstWord,
            var t when t == typeof(short) => unchecked((short)firstWord),
            var t when t == typeof(uint) => PlcRegisterConverter.ReadUInt32(regs, _order),
            var t when t == typeof(int) => PlcRegisterConverter.ReadInt32(regs, _order),
            var t when t == typeof(float) => PlcRegisterConverter.ReadSingle(regs, _order),
            var t when t == typeof(ulong) => ModbusTypedRegisterReader.ReadUInt64(regs, _order),
            var t when t == typeof(long) => unchecked((long)ModbusTypedRegisterReader.ReadUInt64(regs, _order)),
            _ => PlcRegisterConverter.ReadDouble(regs, _order)
        };

        return PlcReadResult<T>.Ok((T)converted);
    }

    private async Task<PlcReadResult<bool>> WriteRegisterValueAsync<T>(ushort addr, T value, CancellationToken ct)
    {
        bool swap = _order is ModbusOrder.ByteSwap or ModbusOrder.LittleEndian;
        switch (value)
        {
            case bool b:
                ushort bv = b ? (ushort)1 : (ushort)0;
                await _master.WriteSingleRegisterAsync(addr, swap ? ModbusTypedRegisterReader.SwapBytes(bv) : bv, _unitId, ct).ConfigureAwait(false);
                return PlcReadResult<bool>.Ok(true);
            case byte u8:
                await _master.WriteSingleRegisterAsync(addr, swap ? ModbusTypedRegisterReader.SwapBytes(u8) : u8, _unitId, ct).ConfigureAwait(false);
                return PlcReadResult<bool>.Ok(true);
            case sbyte s8:
                ushort s8w = unchecked((byte)s8);
                await _master.WriteSingleRegisterAsync(addr, swap ? ModbusTypedRegisterReader.SwapBytes(s8w) : s8w, _unitId, ct).ConfigureAwait(false);
                return PlcReadResult<bool>.Ok(true);
            case ushort u16:
                await _master.WriteSingleRegisterAsync(addr, swap ? ModbusTypedRegisterReader.SwapBytes(u16) : u16, _unitId, ct).ConfigureAwait(false);
                return PlcReadResult<bool>.Ok(true);
            case short i16:
                ushort i16w = unchecked((ushort)i16);
                await _master.WriteSingleRegisterAsync(addr, swap ? ModbusTypedRegisterReader.SwapBytes(i16w) : i16w, _unitId, ct).ConfigureAwait(false);
                return PlcReadResult<bool>.Ok(true);
            case uint u32:
                ushort[] u32Words = new ushort[2];
                PlcRegisterConverter.WriteUInt32(u32, u32Words, _order);
                await _master.WriteMultipleRegistersAsync(addr, u32Words, _unitId, ct).ConfigureAwait(false);
                return PlcReadResult<bool>.Ok(true);
            case int i32:
                ushort[] i32Words = new ushort[2];
                PlcRegisterConverter.WriteInt32(i32, i32Words, _order);
                await _master.WriteMultipleRegistersAsync(addr, i32Words, _unitId, ct).ConfigureAwait(false);
                return PlcReadResult<bool>.Ok(true);
            case float f32:
                ushort[] f32Words = new ushort[2];
                PlcRegisterConverter.WriteSingle(f32, f32Words, _order);
                await _master.WriteMultipleRegistersAsync(addr, f32Words, _unitId, ct).ConfigureAwait(false);
                return PlcReadResult<bool>.Ok(true);
            case ulong u64:
                ushort[] u64Words = new ushort[4];
                ModbusTypedRegisterReader.WriteUInt64(u64, u64Words, _order);
                await _master.WriteMultipleRegistersAsync(addr, u64Words, _unitId, ct).ConfigureAwait(false);
                return PlcReadResult<bool>.Ok(true);
            case long i64:
                ushort[] i64Words = new ushort[4];
                ModbusTypedRegisterReader.WriteUInt64(unchecked((ulong)i64), i64Words, _order);
                await _master.WriteMultipleRegistersAsync(addr, i64Words, _unitId, ct).ConfigureAwait(false);
                return PlcReadResult<bool>.Ok(true);
            case double f64:
                ushort[] f64Words = new ushort[4];
                PlcRegisterConverter.WriteDouble(f64, f64Words, _order);
                await _master.WriteMultipleRegistersAsync(addr, f64Words, _unitId, ct).ConfigureAwait(false);
                return PlcReadResult<bool>.Ok(true);
            default:
                return PlcReadResult<bool>.Fail("UNSUPPORTED_TYPE", $"Type '{typeof(T).Name}' is not supported.");
        }
    }

    private static byte[] UnpackRegisterBytes(ushort[] regs, int length)
    {
        byte[] bytes = new byte[length];
        for (int i = 0; i < regs.Length; i++)
        {
            int byteIndex = i * 2;
            ushort word = regs[i];
            bytes[byteIndex] = (byte)(word >> 8);
            if (byteIndex + 1 < length)
            {
                bytes[byteIndex + 1] = (byte)word;
            }
        }
        return bytes;
    }

    private static PlcReadResult<T> ConvertBitResult<T>(bool bit)
    {
        if (typeof(T) == typeof(bool))
        {
            return PlcReadResult<T>.Ok((T)(object)bit);
        }

        if (typeof(T) == typeof(byte))
        {
            return PlcReadResult<T>.Ok((T)(object)(bit ? (byte)1 : (byte)0));
        }

        if (typeof(T) == typeof(ushort))
        {
            return PlcReadResult<T>.Ok((T)(object)(bit ? (ushort)1 : (ushort)0));
        }

        if (typeof(T) == typeof(int))
        {
            return PlcReadResult<T>.Ok((T)(object)(bit ? 1 : 0));
        }

        return PlcReadResult<T>.Fail("UNSUPPORTED_TYPE", $"Type '{typeof(T).Name}' is not supported for bit tags.");
    }

    private static bool TryToBool<T>(T value, out bool result)
    {
        switch (value)
        {
            case bool b:
                result = b;
                return true;
            case byte u8:
                result = u8 != 0;
                return true;
            case int i32:
                result = i32 != 0;
                return true;
            case ushort u16:
                result = u16 != 0;
                return true;
            default:
                result = false;
                return false;
        }
    }

    private static bool TryParseAddress(string address, out TagArea area, out ushort modbusAddress, out string error)
    {
        area = default;
        modbusAddress = 0;
        if (string.IsNullOrWhiteSpace(address))
        {
            error = "Address cannot be empty.";
            return false;
        }

        ReadOnlySpan<char> trimmed = address.AsSpan().Trim();
        int colon = trimmed.IndexOf(':');
        if (colon <= 0 || colon == trimmed.Length - 1)
        {
            error = $"Address '{address}' must use 'AREA:ADDRESS' format (HR, IR, C, DI).";
            return false;
        }

        ReadOnlySpan<char> prefix = trimmed[..colon];
        ReadOnlySpan<char> number = trimmed[(colon + 1)..];

        if (prefix.Equals("HR", StringComparison.OrdinalIgnoreCase))
        {
            area = TagArea.HoldingRegister;
        }
        else if (prefix.Equals("IR", StringComparison.OrdinalIgnoreCase))
        {
            area = TagArea.InputRegister;
        }
        else if (prefix.Equals("C", StringComparison.OrdinalIgnoreCase))
        {
            area = TagArea.Coil;
        }
        else if (prefix.Equals("DI", StringComparison.OrdinalIgnoreCase))
        {
            area = TagArea.DiscreteInput;
        }
        else
        {
            error = $"Unknown Modbus area in address '{address}'. Expected HR, IR, C, or DI.";
            return false;
        }

        if (!ushort.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out modbusAddress))
        {
            error = $"Invalid Modbus register/coil address in '{address}'.";
            return false;
        }

        error = string.Empty;
        return true;
    }
}
