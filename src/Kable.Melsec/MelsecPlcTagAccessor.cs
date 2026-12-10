namespace Kable.Melsec;

using System;
using System.Buffers.Binary;
using System.Threading;
using System.Threading.Tasks;
using Kable.Core.Plc;
using Kable.Exceptions;
using Kable.Melsec.Protocol;

/// <summary>
/// Non-throwing <see cref="IPlcTagAccessor"/> adapter over <see cref="IMelsecPlcClient"/>.
/// </summary>
public sealed class MelsecPlcTagAccessor : IPlcTagAccessor
{
    private readonly IMelsecPlcClient _client;
    private readonly PlcDataOrder _dataOrder;

    public MelsecPlcTagAccessor(IMelsecPlcClient client, PlcDataOrder dataOrder = PlcDataOrder.WordSwap)
    {
        ArgumentNullException.ThrowIfNull(client);
        _client = client;
        _dataOrder = dataOrder;
    }

    public async Task<PlcReadResult<T>> TryReadAsync<T>(string address, CancellationToken ct = default)
    {
        try
        {
            var parsed = MelsecDeviceAddress.Parse(address);
            object value = await ReadTypedAsync<T>(parsed, ct).ConfigureAwait(false);
            return PlcReadResult<T>.Ok((T)value);
        }
        catch (OperationCanceledException ex)
        {
            return PlcReadResult<T>.Fail("CANCELED", ex.Message, ex);
        }
        catch (MelsecException ex)
        {
            return PlcReadResult<T>.Fail(FormatMelsecErrorCode(ex), ex.Message, ex);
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
            var parsed = MelsecDeviceAddress.Parse(address);
            int wordCount = (length + 1) / 2;
            ushort[] words = await _client.ReadWordsAsync(parsed.Device, parsed.HeadDeviceNo, wordCount, ct).ConfigureAwait(false);
            byte[] raw = new byte[wordCount * 2];
            for (int i = 0; i < words.Length; i++)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(i * 2, 2), words[i]);
            }

            byte[] result = raw.Length == length ? raw : raw[..length];
            return PlcReadResult<byte[]>.Ok(result);
        }
        catch (OperationCanceledException ex)
        {
            return PlcReadResult<byte[]>.Fail("CANCELED", ex.Message, ex);
        }
        catch (MelsecException ex)
        {
            return PlcReadResult<byte[]>.Fail(FormatMelsecErrorCode(ex), ex.Message, ex);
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
            var parsed = MelsecDeviceAddress.Parse(address);
            await WriteTypedAsync(parsed, value, ct).ConfigureAwait(false);
            return PlcReadResult<bool>.Ok(true);
        }
        catch (OperationCanceledException ex)
        {
            return PlcReadResult<bool>.Fail("CANCELED", ex.Message, ex);
        }
        catch (MelsecException ex)
        {
            return PlcReadResult<bool>.Fail(FormatMelsecErrorCode(ex), ex.Message, ex);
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

    private async Task<object> ReadTypedAsync<T>(MelsecDeviceAddress address, CancellationToken ct)
    {
        if (typeof(T) == typeof(bool))
        {
            bool[] bits = await _client.ReadBitsAsync(address.Device, address.HeadDeviceNo, 1, ct).ConfigureAwait(false);
            return bits[0];
        }

        if (typeof(T) == typeof(ushort) || typeof(T) == typeof(short))
        {
            ushort[] words = await _client.ReadWordsAsync(address.Device, address.HeadDeviceNo, 1, ct).ConfigureAwait(false);
            return typeof(T) == typeof(ushort) ? words[0] : unchecked((short)words[0]);
        }

        if (typeof(T) == typeof(uint) || typeof(T) == typeof(int) || typeof(T) == typeof(float))
        {
            ushort[] words = await _client.ReadWordsAsync(address.Device, address.HeadDeviceNo, 2, ct).ConfigureAwait(false);
            if (typeof(T) == typeof(uint)) return PlcRegisterConverter.ReadUInt32(words, _dataOrder);
            if (typeof(T) == typeof(int)) return PlcRegisterConverter.ReadInt32(words, _dataOrder);
            return PlcRegisterConverter.ReadSingle(words, _dataOrder);
        }

        if (typeof(T) == typeof(double))
        {
            ushort[] words = await _client.ReadWordsAsync(address.Device, address.HeadDeviceNo, 4, ct).ConfigureAwait(false);
            return PlcRegisterConverter.ReadDouble(words, _dataOrder);
        }

        if (typeof(T) == typeof(ulong) || typeof(T) == typeof(long))
        {
            ushort[] words = await _client.ReadWordsAsync(address.Device, address.HeadDeviceNo, 4, ct).ConfigureAwait(false);
            ulong u64 = ReadUInt64FromWords(words, _dataOrder);
            return typeof(T) == typeof(ulong) ? u64 : unchecked((long)u64);
        }

        throw new NotSupportedException($"Type '{typeof(T).Name}' is not supported by MelsecPlcTagAccessor.");
    }

    private async Task WriteTypedAsync<T>(MelsecDeviceAddress address, T value, CancellationToken ct)
    {
        switch (value)
        {
            case bool b:
                await _client.WriteBitsAsync(address.Device, address.HeadDeviceNo, [b], ct).ConfigureAwait(false);
                return;
            case ushort u16:
                await _client.WriteWordsAsync(address.Device, address.HeadDeviceNo, [u16], ct).ConfigureAwait(false);
                return;
            case short i16:
                await _client.WriteWordsAsync(address.Device, address.HeadDeviceNo, [unchecked((ushort)i16)], ct).ConfigureAwait(false);
                return;
            case uint u32:
            {
                ushort[] words = new ushort[2];
                PlcRegisterConverter.WriteUInt32(u32, words, _dataOrder);
                await _client.WriteWordsAsync(address.Device, address.HeadDeviceNo, words, ct).ConfigureAwait(false);
                return;
            }
            case int i32:
            {
                ushort[] words = new ushort[2];
                PlcRegisterConverter.WriteInt32(i32, words, _dataOrder);
                await _client.WriteWordsAsync(address.Device, address.HeadDeviceNo, words, ct).ConfigureAwait(false);
                return;
            }
            case float f32:
            {
                ushort[] words = new ushort[2];
                PlcRegisterConverter.WriteSingle(f32, words, _dataOrder);
                await _client.WriteWordsAsync(address.Device, address.HeadDeviceNo, words, ct).ConfigureAwait(false);
                return;
            }
            case double f64:
            {
                ushort[] words = new ushort[4];
                PlcRegisterConverter.WriteDouble(f64, words, _dataOrder);
                await _client.WriteWordsAsync(address.Device, address.HeadDeviceNo, words, ct).ConfigureAwait(false);
                return;
            }
            case ulong u64:
            {
                ushort[] words = new ushort[4];
                WriteUInt64ToWords(u64, words, _dataOrder);
                await _client.WriteWordsAsync(address.Device, address.HeadDeviceNo, words, ct).ConfigureAwait(false);
                return;
            }
            case long i64:
            {
                ushort[] words = new ushort[4];
                WriteUInt64ToWords(unchecked((ulong)i64), words, _dataOrder);
                await _client.WriteWordsAsync(address.Device, address.HeadDeviceNo, words, ct).ConfigureAwait(false);
                return;
            }
            default:
                throw new NotSupportedException($"Type '{typeof(T).Name}' is not supported by MelsecPlcTagAccessor.");
        }
    }

    private static ulong ReadUInt64FromWords(ReadOnlySpan<ushort> words, PlcDataOrder order)
    {
        ushort[] highLow = [words[0], words[1]];
        ushort[] lowHigh = [words[2], words[3]];
        bool reverseWords = order is PlcDataOrder.WordSwap or PlcDataOrder.LittleEndian;
        uint first = PlcRegisterConverter.ReadUInt32(reverseWords ? lowHigh : highLow, order);
        uint second = PlcRegisterConverter.ReadUInt32(reverseWords ? highLow : lowHigh, order);
        return ((ulong)first << 32) | second;
    }

    private static void WriteUInt64ToWords(ulong value, Span<ushort> destination, PlcDataOrder order)
    {
        uint high = (uint)(value >> 32);
        uint low = (uint)value;
        bool reverseWords = order is PlcDataOrder.WordSwap or PlcDataOrder.LittleEndian;
        PlcRegisterConverter.WriteUInt32(reverseWords ? low : high, destination.Slice(0, 2), order);
        PlcRegisterConverter.WriteUInt32(reverseWords ? high : low, destination.Slice(2, 2), order);
    }

    private static string FormatMelsecErrorCode(MelsecException ex) =>
        ex.EndCode.HasValue ? $"0x{ex.EndCode.Value:X4}" : "MELSEC_ERROR";
}
