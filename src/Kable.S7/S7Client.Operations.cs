namespace Kable.S7;

using System;
using System.Threading;
using System.Threading.Tasks;
using Kable.Engine;
using Kable.S7.Protocol;

public sealed partial class S7Client
{
    public async Task<byte[]> ReadBytesAsync(S7Area area, ushort dbNumber, int byteOffset, int length, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        ValidateByteAddressArgs(area, dbNumber, byteOffset);
        if (length == 0)
        {
            return [];
        }

        var session = RequireConnectedSession();
        int maxChunk = Math.Max(1, _negotiatedPduSize - S7ProtocolConstants.S7ReadVarResponseOverhead);
        if (length <= maxChunk)
        {
            return await ReadSingleChunkAsync(session, area, dbNumber, byteOffset, length, ct).ConfigureAwait(false);
        }

        byte[] result = new byte[length];
        int offset = 0;
        while (offset < length)
        {
            int chunkLength = Math.Min(maxChunk, length - offset);
            byte[] chunk = await ReadSingleChunkAsync(session, area, dbNumber, byteOffset + offset, chunkLength, ct).ConfigureAwait(false);
            chunk.CopyTo(result.AsSpan(offset));
            offset += chunkLength;
        }

        return result;
    }

    public async Task WriteBytesAsync(S7Area area, ushort dbNumber, int byteOffset, ReadOnlyMemory<byte> data, CancellationToken ct = default)
    {
        ValidateByteAddressArgs(area, dbNumber, byteOffset);
        if (data.IsEmpty)
        {
            return;
        }

        var session = RequireConnectedSession();
        int maxChunk = Math.Max(1, _negotiatedPduSize - S7ProtocolConstants.S7WriteVarRequestOverhead);
        int offset = 0;
        while (offset < data.Length)
        {
            int chunkLength = Math.Min(maxChunk, data.Length - offset);
            ushort pduRef = NextPduReference();
            var req = S7PduBuilder.BuildWriteVarRequest(
                pduRef,
                area,
                dbNumber,
                byteOffset + offset,
                bitOffset: 0,
                S7TransportSize.Byte,
                checked((ushort)chunkLength),
                S7DataTransportSize.ByteWordDWord,
                data.Span.Slice(offset, chunkLength));

            var reply = await session.RequestAsync<S7Frame>(req, DefaultTimeout, ct).ConfigureAwait(false);
            S7PduParser.ParseWriteVarResponse(reply, pduRef);
            offset += chunkLength;
        }
    }

    public async Task<bool> ReadBitAsync(S7Area area, ushort dbNumber, int byteOffset, byte bitOffset, CancellationToken ct = default)
    {
        var session = RequireConnectedSession();
        ushort pduRef = NextPduReference();
        var req = S7PduBuilder.BuildReadVarRequest(
            pduRef,
            area,
            dbNumber,
            byteOffset,
            bitOffset,
            S7TransportSize.Bit,
            count: 1);

        var reply = await session.RequestAsync<S7Frame>(req, DefaultTimeout, ct).ConfigureAwait(false);
        byte[] data = S7PduParser.ParseReadVarResponse(reply, pduRef);
        if (data.Length < 1)
        {
            throw new S7Exception("S7 ReadBit response returned empty data.");
        }

        return data[0] != 0;
    }

    public async Task WriteBitAsync(S7Area area, ushort dbNumber, int byteOffset, byte bitOffset, bool value, CancellationToken ct = default)
    {
        var session = RequireConnectedSession();
        ushort pduRef = NextPduReference();
        ReadOnlySpan<byte> payload = [value ? (byte)0x01 : (byte)0x00];
        var req = S7PduBuilder.BuildWriteVarRequest(
            pduRef,
            area,
            dbNumber,
            byteOffset,
            bitOffset,
            S7TransportSize.Bit,
            itemCount: 1,
            S7DataTransportSize.Bit,
            payload);

        var reply = await session.RequestAsync<S7Frame>(req, DefaultTimeout, ct).ConfigureAwait(false);
        S7PduParser.ParseWriteVarResponse(reply, pduRef);
    }

    private async Task<byte[]> ReadSingleChunkAsync(
        IDeviceSession<S7Frame> session,
        S7Area area,
        ushort dbNumber,
        int byteOffset,
        int length,
        CancellationToken ct)
    {
        ushort pduRef = NextPduReference();
        var req = S7PduBuilder.BuildReadVarRequest(
            pduRef,
            area,
            dbNumber,
            byteOffset,
            bitOffset: 0,
            S7TransportSize.Byte,
            checked((ushort)length));

        var reply = await session.RequestAsync<S7Frame>(req, DefaultTimeout, ct).ConfigureAwait(false);
        byte[] chunk = S7PduParser.ParseReadVarResponse(reply, pduRef);
        if (chunk.Length != length)
        {
            throw new S7Exception($"S7 ReadVar returned {chunk.Length} bytes, expected {length}.");
        }

        return chunk;
    }

    private static void ValidateByteAddressArgs(S7Area area, ushort dbNumber, int byteOffset)
    {
        if (area == S7Area.DataBlock && dbNumber == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(dbNumber), "DB number must be >= 1 for DataBlock access.");
        }

        if (byteOffset < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(byteOffset), "Byte offset must be non-negative.");
        }
    }
}
