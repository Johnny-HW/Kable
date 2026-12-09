namespace Kable.S7;

using System;
using System.Buffers.Binary;
using System.Threading;
using System.Threading.Tasks;
using Kable.S7.Protocol;

public sealed partial class S7Client
{
    public Task<byte[]> ReadBytesAsync(string address, int length, CancellationToken ct = default)
    {
        var parsed = ParseNonBitAddress(address);
        return ReadBytesAsync(parsed.Area, parsed.DbNumber, parsed.ByteOffset, length, ct);
    }

    public Task WriteBytesAsync(string address, ReadOnlyMemory<byte> data, CancellationToken ct = default)
    {
        var parsed = ParseNonBitAddress(address);
        return WriteBytesAsync(parsed.Area, parsed.DbNumber, parsed.ByteOffset, data, ct);
    }

    public Task<bool> ReadBitAsync(string address, CancellationToken ct = default)
    {
        var parsed = ParseBitAddress(address);
        return ReadBitAsync(parsed.Area, parsed.DbNumber, parsed.ByteOffset, parsed.BitOffset, ct);
    }

    public Task WriteBitAsync(string address, bool value, CancellationToken ct = default)
    {
        var parsed = ParseBitAddress(address);
        return WriteBitAsync(parsed.Area, parsed.DbNumber, parsed.ByteOffset, parsed.BitOffset, value, ct);
    }

    public async Task<short> ReadInt16Async(S7Area area, ushort dbNumber, int byteOffset, CancellationToken ct = default)
    {
        byte[] bytes = await ReadBytesAsync(area, dbNumber, byteOffset, sizeof(short), ct).ConfigureAwait(false);
        return BinaryPrimitives.ReadInt16BigEndian(bytes);
    }

    public Task<short> ReadInt16Async(string address, CancellationToken ct = default)
    {
        var parsed = ParseNonBitAddress(address);
        return ReadInt16Async(parsed.Area, parsed.DbNumber, parsed.ByteOffset, ct);
    }

    public async Task<int> ReadInt32Async(S7Area area, ushort dbNumber, int byteOffset, CancellationToken ct = default)
    {
        byte[] bytes = await ReadBytesAsync(area, dbNumber, byteOffset, sizeof(int), ct).ConfigureAwait(false);
        return BinaryPrimitives.ReadInt32BigEndian(bytes);
    }

    public Task<int> ReadInt32Async(string address, CancellationToken ct = default)
    {
        var parsed = ParseNonBitAddress(address);
        return ReadInt32Async(parsed.Area, parsed.DbNumber, parsed.ByteOffset, ct);
    }

    public async Task<float> ReadSingleAsync(S7Area area, ushort dbNumber, int byteOffset, CancellationToken ct = default)
    {
        byte[] bytes = await ReadBytesAsync(area, dbNumber, byteOffset, sizeof(float), ct).ConfigureAwait(false);
        return BinaryPrimitives.ReadSingleBigEndian(bytes);
    }

    public Task<float> ReadSingleAsync(string address, CancellationToken ct = default)
    {
        var parsed = ParseNonBitAddress(address);
        return ReadSingleAsync(parsed.Area, parsed.DbNumber, parsed.ByteOffset, ct);
    }

    public Task WriteInt16Async(S7Area area, ushort dbNumber, int byteOffset, short value, CancellationToken ct = default)
    {
        byte[] buffer = new byte[sizeof(short)];
        BinaryPrimitives.WriteInt16BigEndian(buffer, value);
        return WriteBytesAsync(area, dbNumber, byteOffset, buffer, ct);
    }

    public Task WriteInt16Async(string address, short value, CancellationToken ct = default)
    {
        var parsed = ParseNonBitAddress(address);
        return WriteInt16Async(parsed.Area, parsed.DbNumber, parsed.ByteOffset, value, ct);
    }

    public Task WriteInt32Async(S7Area area, ushort dbNumber, int byteOffset, int value, CancellationToken ct = default)
    {
        byte[] buffer = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32BigEndian(buffer, value);
        return WriteBytesAsync(area, dbNumber, byteOffset, buffer, ct);
    }

    public Task WriteInt32Async(string address, int value, CancellationToken ct = default)
    {
        var parsed = ParseNonBitAddress(address);
        return WriteInt32Async(parsed.Area, parsed.DbNumber, parsed.ByteOffset, value, ct);
    }

    public Task WriteSingleAsync(S7Area area, ushort dbNumber, int byteOffset, float value, CancellationToken ct = default)
    {
        byte[] buffer = new byte[sizeof(float)];
        BinaryPrimitives.WriteSingleBigEndian(buffer, value);
        return WriteBytesAsync(area, dbNumber, byteOffset, buffer, ct);
    }

    public Task WriteSingleAsync(string address, float value, CancellationToken ct = default)
    {
        var parsed = ParseNonBitAddress(address);
        return WriteSingleAsync(parsed.Area, parsed.DbNumber, parsed.ByteOffset, value, ct);
    }

    private static S7Address ParseNonBitAddress(string address)
    {
        var parsed = S7Address.Parse(address);
        if (parsed.Kind == S7AddressKind.Bit)
        {
            throw new ArgumentException(
                $"Bit address '{address}' cannot be used for byte or multi-byte operations.",
                nameof(address));
        }

        return parsed;
    }

    private static S7Address ParseBitAddress(string address)
    {
        var parsed = S7Address.Parse(address);
        if (parsed.Kind != S7AddressKind.Bit)
        {
            throw new ArgumentException(
                $"Address '{address}' is not a bit address.",
                nameof(address));
        }

        return parsed;
    }
}
