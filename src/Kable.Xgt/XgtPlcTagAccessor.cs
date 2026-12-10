namespace Kable.Xgt;

using System;
using System.Buffers.Binary;
using System.Threading;
using System.Threading.Tasks;
using Kable.Core.Plc;
using Kable.Exceptions;
using Kable.Xgt.Protocol;

/// <summary>
/// Non-throwing <see cref="IPlcTagAccessor"/> adapter over <see cref="IXgtClient"/>.
/// </summary>
public sealed class XgtPlcTagAccessor : IPlcTagAccessor
{
    private readonly IXgtClient _client;

    public XgtPlcTagAccessor(IXgtClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        _client = client;
    }

    public async Task<PlcReadResult<T>> TryReadAsync<T>(string address, CancellationToken ct = default)
    {
        try
        {
            object value = await ReadTypedAsync<T>(address, ct).ConfigureAwait(false);
            return PlcReadResult<T>.Ok((T)value);
        }
        catch (OperationCanceledException ex)
        {
            return PlcReadResult<T>.Fail("CANCELED", ex.Message, ex);
        }
        catch (XgtException ex)
        {
            return PlcReadResult<T>.Fail(FormatXgtErrorCode(ex), ex.Message, ex);
        }
        catch (KableException ex)
        {
            return PlcReadResult<T>.Fail(ex.ErrorCode.ToString(), ex.Message, ex);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return PlcReadResult<T>.Fail("INVALID_REQUEST", ex.Message, ex);
        }
    }

    public async Task<PlcReadResult<byte[]>> TryReadBytesAsync(string address, int length, CancellationToken ct = default)
    {
        if (length <= 0)
        {
            return PlcReadResult<byte[]>.Fail("INVALID_LENGTH", "Byte length must be positive.");
        }

        try
        {
            byte[] data = await _client.ReadBytesAsync(address, length, ct).ConfigureAwait(false);
            return PlcReadResult<byte[]>.Ok(data);
        }
        catch (OperationCanceledException ex)
        {
            return PlcReadResult<byte[]>.Fail("CANCELED", ex.Message, ex);
        }
        catch (XgtException ex)
        {
            return PlcReadResult<byte[]>.Fail(FormatXgtErrorCode(ex), ex.Message, ex);
        }
        catch (KableException ex)
        {
            return PlcReadResult<byte[]>.Fail(ex.ErrorCode.ToString(), ex.Message, ex);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return PlcReadResult<byte[]>.Fail("INVALID_REQUEST", ex.Message, ex);
        }
    }

    public async Task<PlcReadResult<bool>> TryWriteAsync<T>(string address, T value, CancellationToken ct = default)
    {
        try
        {
            await WriteTypedAsync(address, value, ct).ConfigureAwait(false);
            return PlcReadResult<bool>.Ok(true);
        }
        catch (OperationCanceledException ex)
        {
            return PlcReadResult<bool>.Fail("CANCELED", ex.Message, ex);
        }
        catch (XgtException ex)
        {
            return PlcReadResult<bool>.Fail(FormatXgtErrorCode(ex), ex.Message, ex);
        }
        catch (KableException ex)
        {
            return PlcReadResult<bool>.Fail(ex.ErrorCode.ToString(), ex.Message, ex);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return PlcReadResult<bool>.Fail("INVALID_REQUEST", ex.Message, ex);
        }
    }

    private async Task<object> ReadTypedAsync<T>(string address, CancellationToken ct)
    {
        if (typeof(T) == typeof(bool))
        {
            return await _client.ReadBitAsync(address, ct).ConfigureAwait(false);
        }

        if (typeof(T) == typeof(byte[]))
        {
            return await _client.ReadVariableAsync(address, ct).ConfigureAwait(false);
        }

        if (typeof(T) == typeof(byte) || typeof(T) == typeof(sbyte))
        {
            byte[] raw = await _client.ReadBytesAsync(address, 1, ct).ConfigureAwait(false);
            return typeof(T) == typeof(byte) ? raw[0] : unchecked((sbyte)raw[0]);
        }

        if (typeof(T) == typeof(ushort) || typeof(T) == typeof(short))
        {
            byte[] raw = await _client.ReadBytesAsync(address, 2, ct).ConfigureAwait(false);
            ushort u16 = BinaryPrimitives.ReadUInt16LittleEndian(raw);
            return typeof(T) == typeof(ushort) ? u16 : unchecked((short)u16);
        }

        if (typeof(T) == typeof(uint) || typeof(T) == typeof(int) || typeof(T) == typeof(float))
        {
            byte[] raw = await _client.ReadBytesAsync(address, 4, ct).ConfigureAwait(false);
            if (typeof(T) == typeof(uint)) return BinaryPrimitives.ReadUInt32LittleEndian(raw);
            if (typeof(T) == typeof(int)) return BinaryPrimitives.ReadInt32LittleEndian(raw);
            return BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(raw));
        }

        if (typeof(T) == typeof(ulong) || typeof(T) == typeof(long) || typeof(T) == typeof(double))
        {
            byte[] raw = await _client.ReadBytesAsync(address, 8, ct).ConfigureAwait(false);
            if (typeof(T) == typeof(ulong)) return BinaryPrimitives.ReadUInt64LittleEndian(raw);
            if (typeof(T) == typeof(long)) return BinaryPrimitives.ReadInt64LittleEndian(raw);
            return BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(raw));
        }

        throw new NotSupportedException($"Type '{typeof(T).Name}' is not supported by XgtPlcTagAccessor.");
    }

    private async Task WriteTypedAsync<T>(string address, T value, CancellationToken ct)
    {
        switch (value)
        {
            case bool b:
                await _client.WriteBitAsync(address, b, ct).ConfigureAwait(false);
                return;
            case byte[] bytes:
                await _client.WriteBytesAsync(address, bytes, ct).ConfigureAwait(false);
                return;
            case byte u8:
                await _client.WriteBytesAsync(address, new[] { u8 }, ct).ConfigureAwait(false);
                return;
            case sbyte i8:
                await _client.WriteBytesAsync(address, new[] { unchecked((byte)i8) }, ct).ConfigureAwait(false);
                return;
            case ushort u16:
            {
                byte[] buf = new byte[2];
                BinaryPrimitives.WriteUInt16LittleEndian(buf, u16);
                await _client.WriteBytesAsync(address, buf, ct).ConfigureAwait(false);
                return;
            }
            case short i16:
            {
                byte[] buf = new byte[2];
                BinaryPrimitives.WriteInt16LittleEndian(buf, i16);
                await _client.WriteBytesAsync(address, buf, ct).ConfigureAwait(false);
                return;
            }
            case uint u32:
            {
                byte[] buf = new byte[4];
                BinaryPrimitives.WriteUInt32LittleEndian(buf, u32);
                await _client.WriteBytesAsync(address, buf, ct).ConfigureAwait(false);
                return;
            }
            case int i32:
            {
                byte[] buf = new byte[4];
                BinaryPrimitives.WriteInt32LittleEndian(buf, i32);
                await _client.WriteBytesAsync(address, buf, ct).ConfigureAwait(false);
                return;
            }
            case float f32:
            {
                byte[] buf = new byte[4];
                BinaryPrimitives.WriteInt32LittleEndian(buf, BitConverter.SingleToInt32Bits(f32));
                await _client.WriteBytesAsync(address, buf, ct).ConfigureAwait(false);
                return;
            }
            case ulong u64:
            {
                byte[] buf = new byte[8];
                BinaryPrimitives.WriteUInt64LittleEndian(buf, u64);
                await _client.WriteBytesAsync(address, buf, ct).ConfigureAwait(false);
                return;
            }
            case long i64:
            {
                byte[] buf = new byte[8];
                BinaryPrimitives.WriteInt64LittleEndian(buf, i64);
                await _client.WriteBytesAsync(address, buf, ct).ConfigureAwait(false);
                return;
            }
            case double f64:
            {
                byte[] buf = new byte[8];
                BinaryPrimitives.WriteInt64LittleEndian(buf, BitConverter.DoubleToInt64Bits(f64));
                await _client.WriteBytesAsync(address, buf, ct).ConfigureAwait(false);
                return;
            }
            default:
                throw new NotSupportedException($"Type '{typeof(T).Name}' is not supported by XgtPlcTagAccessor.");
        }
    }

    private static string FormatXgtErrorCode(XgtException ex)
    {
        if (ex.ErrorCode != 0) return $"0x{ex.ErrorCode:X4}";
        if (ex.ErrorStatus != 0) return $"0x{ex.ErrorStatus:X4}";
        return "XGT_ERROR";
    }
}
