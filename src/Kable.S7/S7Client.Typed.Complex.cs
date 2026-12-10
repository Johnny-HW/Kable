namespace Kable.S7;

using System;
using System.Buffers;
using System.Threading;
using System.Threading.Tasks;
using Kable.Core.Plc;
using Kable.S7.Protocol;

public sealed partial class S7Client
{
    public async Task<DateTime> ReadDateAndTimeAsync(S7Area area, ushort dbNumber, int byteOffset, CancellationToken ct = default)
    {
        byte[] bytes = await ReadBytesAsync(area, dbNumber, byteOffset, S7TypeConverter.DateAndTimeByteLength, ct).ConfigureAwait(false);
        return S7TypeConverter.DecodeDateAndTime(bytes);
    }

    public Task<DateTime> ReadDateAndTimeAsync(string address, CancellationToken ct = default)
    {
        var parsed = ParseNonBitAddress(address);
        return ReadDateAndTimeAsync(parsed.Area, parsed.DbNumber, parsed.ByteOffset, ct);
    }

    public Task WriteDateAndTimeAsync(S7Area area, ushort dbNumber, int byteOffset, DateTime value, CancellationToken ct = default)
    {
        byte[] buffer = new byte[S7TypeConverter.DateAndTimeByteLength];
        S7TypeConverter.EncodeDateAndTime(value, buffer);
        return WriteBytesAsync(area, dbNumber, byteOffset, buffer, ct);
    }

    public Task WriteDateAndTimeAsync(string address, DateTime value, CancellationToken ct = default)
    {
        var parsed = ParseNonBitAddress(address);
        return WriteDateAndTimeAsync(parsed.Area, parsed.DbNumber, parsed.ByteOffset, value, ct);
    }

    public async Task<TimeSpan> ReadS5TimeAsync(S7Area area, ushort dbNumber, int byteOffset, CancellationToken ct = default)
    {
        byte[] bytes = await ReadBytesAsync(area, dbNumber, byteOffset, S7TypeConverter.S5TimeByteLength, ct).ConfigureAwait(false);
        return S7TypeConverter.DecodeS5Time(bytes);
    }

    public Task<TimeSpan> ReadS5TimeAsync(string address, CancellationToken ct = default)
    {
        var parsed = ParseNonBitAddress(address);
        return ReadS5TimeAsync(parsed.Area, parsed.DbNumber, parsed.ByteOffset, ct);
    }

    public Task WriteS5TimeAsync(S7Area area, ushort dbNumber, int byteOffset, TimeSpan value, CancellationToken ct = default)
    {
        byte[] buffer = new byte[S7TypeConverter.S5TimeByteLength];
        S7TypeConverter.EncodeS5Time(value, buffer);
        return WriteBytesAsync(area, dbNumber, byteOffset, buffer, ct);
    }

    public Task WriteS5TimeAsync(string address, TimeSpan value, CancellationToken ct = default)
    {
        var parsed = ParseNonBitAddress(address);
        return WriteS5TimeAsync(parsed.Area, parsed.DbNumber, parsed.ByteOffset, value, ct);
    }

    public Task<T> ReadStructAsync<T>(IS7StructCodec<T> codec, CancellationToken ct = default)
        => ReadStructAsync(codec, byteOffset: 0, ct);

    public async Task<T> ReadStructAsync<T>(IS7StructCodec<T> codec, int byteOffset, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(codec);
        if (codec.ByteLength < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(codec), "Codec ByteLength must be non-negative.");
        }

        byte[] bytes = await ReadBytesAsync(S7Area.DataBlock, codec.DbNumber, byteOffset, codec.ByteLength, ct).ConfigureAwait(false);
        return codec.ReadFrom(bytes);
    }

    public Task WriteStructAsync<T>(IS7StructCodec<T> codec, T value, CancellationToken ct = default)
        => WriteStructAsync(codec, byteOffset: 0, value, ct);

    public async Task WriteStructAsync<T>(IS7StructCodec<T> codec, int byteOffset, T value, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(codec);
        if (codec.ByteLength < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(codec), "Codec ByteLength must be non-negative.");
        }

        if (codec.ByteLength == 0)
        {
            return;
        }

        byte[] buffer = ArrayPool<byte>.Shared.Rent(codec.ByteLength);
        try
        {
            codec.WriteTo(value, buffer.AsSpan(0, codec.ByteLength));
            await WriteBytesAsync(S7Area.DataBlock, codec.DbNumber, byteOffset, buffer.AsMemory(0, codec.ByteLength), ct).ConfigureAwait(false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
