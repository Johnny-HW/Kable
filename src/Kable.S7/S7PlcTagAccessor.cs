namespace Kable.S7;

using System;
using System.Buffers.Binary;
using System.Threading;
using System.Threading.Tasks;
using Kable.Core.Plc;
using Kable.Exceptions;

/// <summary>
/// Non-throwing <see cref="IPlcTagAccessor"/> implementation backed by <see cref="IS7Client"/>.
/// </summary>
public sealed class S7PlcTagAccessor : IPlcTagAccessor
{
    private readonly IS7Client _client;

    public S7PlcTagAccessor(IS7Client client)
    {
        ArgumentNullException.ThrowIfNull(client);
        _client = client;
    }

    public async Task<PlcReadResult<T>> TryReadAsync<T>(string address, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(address))
        {
            return PlcReadResult<T>.Fail("INVALID_ADDRESS", "PLC address cannot be null or whitespace.");
        }

        try
        {
            object value = await ReadTypedCoreAsync(typeof(T), address, ct).ConfigureAwait(false);
            return PlcReadResult<T>.Ok((T)value);
        }
        catch (NotSupportedException ex)
        {
            return PlcReadResult<T>.Fail("UNSUPPORTED_TYPE", ex.Message, ex);
        }
        catch (Exception ex) when (IsAddressException(ex))
        {
            return PlcReadResult<T>.Fail("INVALID_ADDRESS", ex.Message, ex);
        }
        catch (OperationCanceledException ex)
        {
            return PlcReadResult<T>.Fail("CANCELED", ex.Message, ex);
        }
        catch (KableException ex)
        {
            return PlcReadResult<T>.Fail(ex.ErrorCode.ToString(), ex.Message, ex);
        }
        catch (TimeoutException ex)
        {
            return PlcReadResult<T>.Fail("TIMEOUT", ex.Message, ex);
        }
        catch (Exception ex)
        {
            return PlcReadResult<T>.Fail("READ_ERROR", ex.Message, ex);
        }
    }

    public async Task<PlcReadResult<byte[]>> TryReadBytesAsync(string address, int length, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(address))
        {
            return PlcReadResult<byte[]>.Fail("INVALID_ADDRESS", "PLC address cannot be null or whitespace.");
        }

        try
        {
            byte[] bytes = await _client.ReadBytesAsync(address, length, ct).ConfigureAwait(false);
            return PlcReadResult<byte[]>.Ok(bytes);
        }
        catch (Exception ex) when (IsAddressException(ex))
        {
            return PlcReadResult<byte[]>.Fail("INVALID_ADDRESS", ex.Message, ex);
        }
        catch (OperationCanceledException ex)
        {
            return PlcReadResult<byte[]>.Fail("CANCELED", ex.Message, ex);
        }
        catch (KableException ex)
        {
            return PlcReadResult<byte[]>.Fail(ex.ErrorCode.ToString(), ex.Message, ex);
        }
        catch (TimeoutException ex)
        {
            return PlcReadResult<byte[]>.Fail("TIMEOUT", ex.Message, ex);
        }
        catch (Exception ex)
        {
            return PlcReadResult<byte[]>.Fail("READ_ERROR", ex.Message, ex);
        }
    }

    public async Task<PlcReadResult<bool>> TryWriteAsync<T>(string address, T value, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(address))
        {
            return PlcReadResult<bool>.Fail("INVALID_ADDRESS", "PLC address cannot be null or whitespace.");
        }

        try
        {
            await WriteTypedCoreAsync(typeof(T), address, value, ct).ConfigureAwait(false);
            return PlcReadResult<bool>.Ok(true);
        }
        catch (NotSupportedException ex)
        {
            return PlcReadResult<bool>.Fail("UNSUPPORTED_TYPE", ex.Message, ex);
        }
        catch (Exception ex) when (IsAddressException(ex))
        {
            return PlcReadResult<bool>.Fail("INVALID_ADDRESS", ex.Message, ex);
        }
        catch (OperationCanceledException ex)
        {
            return PlcReadResult<bool>.Fail("CANCELED", ex.Message, ex);
        }
        catch (KableException ex)
        {
            return PlcReadResult<bool>.Fail(ex.ErrorCode.ToString(), ex.Message, ex);
        }
        catch (TimeoutException ex)
        {
            return PlcReadResult<bool>.Fail("TIMEOUT", ex.Message, ex);
        }
        catch (Exception ex)
        {
            return PlcReadResult<bool>.Fail("WRITE_ERROR", ex.Message, ex);
        }
    }

    private async Task<object> ReadTypedCoreAsync(Type type, string address, CancellationToken ct)
    {
        if (type == typeof(bool)) return await _client.ReadBitAsync(address, ct).ConfigureAwait(false);
        if (type == typeof(byte)) return (await _client.ReadBytesAsync(address, 1, ct).ConfigureAwait(false))[0];
        if (type == typeof(short)) return await _client.ReadInt16Async(address, ct).ConfigureAwait(false);
        if (type == typeof(ushort)) return BinaryPrimitives.ReadUInt16BigEndian(await _client.ReadBytesAsync(address, sizeof(ushort), ct).ConfigureAwait(false));
        if (type == typeof(int)) return await _client.ReadInt32Async(address, ct).ConfigureAwait(false);
        if (type == typeof(uint)) return BinaryPrimitives.ReadUInt32BigEndian(await _client.ReadBytesAsync(address, sizeof(uint), ct).ConfigureAwait(false));
        if (type == typeof(float)) return await _client.ReadSingleAsync(address, ct).ConfigureAwait(false);
        if (type == typeof(double)) return BinaryPrimitives.ReadDoubleBigEndian(await _client.ReadBytesAsync(address, sizeof(double), ct).ConfigureAwait(false));
        if (type == typeof(string)) return await _client.ReadS7StringAsync(address, ct: ct).ConfigureAwait(false);
        if (type == typeof(DateTime)) return await _client.ReadDateAndTimeAsync(address, ct).ConfigureAwait(false);
        if (type == typeof(TimeSpan)) return await _client.ReadS5TimeAsync(address, ct).ConfigureAwait(false);

        throw new NotSupportedException($"Type '{type.Name}' is not supported by S7PlcTagAccessor.");
    }

    private Task WriteTypedCoreAsync<T>(Type type, string address, T value, CancellationToken ct)
    {
        if (type == typeof(bool)) return _client.WriteBitAsync(address, (bool)(object)value!, ct);
        if (type == typeof(byte)) return _client.WriteBytesAsync(address, new[] { (byte)(object)value! }, ct);
        if (type == typeof(short)) return _client.WriteInt16Async(address, (short)(object)value!, ct);
        if (type == typeof(ushort))
        {
            byte[] buf = new byte[sizeof(ushort)];
            BinaryPrimitives.WriteUInt16BigEndian(buf, (ushort)(object)value!);
            return _client.WriteBytesAsync(address, buf, ct);
        }
        if (type == typeof(int)) return _client.WriteInt32Async(address, (int)(object)value!, ct);
        if (type == typeof(uint))
        {
            byte[] buf = new byte[sizeof(uint)];
            BinaryPrimitives.WriteUInt32BigEndian(buf, (uint)(object)value!);
            return _client.WriteBytesAsync(address, buf, ct);
        }
        if (type == typeof(float)) return _client.WriteSingleAsync(address, (float)(object)value!, ct);
        if (type == typeof(double))
        {
            byte[] buf = new byte[sizeof(double)];
            BinaryPrimitives.WriteDoubleBigEndian(buf, (double)(object)value!);
            return _client.WriteBytesAsync(address, buf, ct);
        }
        if (type == typeof(string)) return _client.WriteS7StringAsync(address, (string)(object)value!, ct: ct);
        if (type == typeof(DateTime)) return _client.WriteDateAndTimeAsync(address, (DateTime)(object)value!, ct);
        if (type == typeof(TimeSpan)) return _client.WriteS5TimeAsync(address, (TimeSpan)(object)value!, ct);
        if (type == typeof(byte[])) return _client.WriteBytesAsync(address, (byte[])(object)value!, ct);

        throw new NotSupportedException($"Type '{type.Name}' is not supported by S7PlcTagAccessor.");
    }

    private static bool IsAddressException(Exception ex)
        => ex is FormatException or ArgumentException;
}
