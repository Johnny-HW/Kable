namespace Kable.S7.Protocol;

using System;
using System.Buffers.Binary;
using System.Collections.Generic;

/// <summary>
/// Builds and parses S7comm multi-variable ReadVar/WriteVar PDUs with 2-byte even alignment fill bytes.
/// </summary>
public static class S7MultiVarBuilder
{
    public static S7Frame BuildReadVarBatchRequest(
        ushort pduReference,
        IReadOnlyList<S7DataItem> items,
        int startIndex = 0,
        int? count = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        int itemCount = count ?? (items.Count - startIndex);
        if (itemCount <= 0 || itemCount > 255 || startIndex < 0 || startIndex + itemCount > items.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(count), "Multi-Var Read batch count must be between 1 and 255.");
        }

        ushort paramLength = checked((ushort)(2 + (itemCount * S7ProtocolConstants.S7VarSpecItemSize)));
        byte[] pdu = new byte[S7ProtocolConstants.S7JobHeaderSize + paramLength];
        S7PduBuilder.WriteJobHeader(pdu, pduReference, paramLength, dataLength: 0);

        Span<byte> param = pdu.AsSpan(S7ProtocolConstants.S7JobHeaderSize);
        param[0] = (byte)S7Function.ReadVar;
        param[1] = (byte)itemCount;

        for (int i = 0; i < itemCount; i++)
        {
            S7DataItem item = items[startIndex + i] ?? throw new ArgumentNullException(nameof(items), "Multi-Var read item cannot be null.");
            item.Validate(nameof(items));
            ushort specCount = item.TransportSize == S7TransportSize.Bit ? (ushort)1 : checked((ushort)item.Length);
            S7PduBuilder.WriteVarSpecItem(
                param.Slice(2 + (i * S7ProtocolConstants.S7VarSpecItemSize), S7ProtocolConstants.S7VarSpecItemSize),
                item.Area,
                item.DbNumber,
                item.ByteOffset,
                item.BitOffset,
                item.TransportSize,
                specCount);
        }

        return S7Frame.CreateCotpData(pdu);
    }

    public static byte[][] ParseReadVarBatchResponse(S7Frame frame, ushort expectedPduReference, int expectedItemCount)
    {
        S7PduParser.ValidateAckData(frame, expectedPduReference, S7Function.ReadVar, out var param, out var data);
        if (param.Length < 2 || param[1] < expectedItemCount)
        {
            throw new S7Exception(
                $"S7 ReadVar multi-item response contained {(param.Length >= 2 ? param[1] : 0)} items, expected {expectedItemCount}.");
        }

        byte[][] results = new byte[expectedItemCount][];
        int offset = 0;

        for (int i = 0; i < expectedItemCount; i++)
        {
            if (offset >= data.Length)
            {
                throw new S7Exception($"S7 ReadVar multi-item response truncated before item {i}.");
            }

            var returnCode = (S7ReturnCode)data[offset];
            if (returnCode != S7ReturnCode.Success)
            {
                throw new S7Exception(
                    $"S7 ReadVar item {i} failed with return code 0x{(byte)returnCode:X2} ({returnCode}).",
                    returnCode: returnCode);
            }

            if (offset + 4 > data.Length)
            {
                throw new S7Exception($"S7 ReadVar item {i} header is truncated.");
            }

            var transportSize = (S7DataTransportSize)data[offset + 1];
            ushort rawLength = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(offset + 2, 2));
            int byteLength = transportSize is S7DataTransportSize.ByteWordDWord or S7DataTransportSize.Integer
                ? (rawLength + 7) / 8
                : rawLength;

            if (offset + 4 + byteLength > data.Length)
            {
                throw new S7Exception($"S7 ReadVar item {i} payload ({byteLength} bytes) exceeds available data.");
            }

            results[i] = data.Slice(offset + 4, byteLength).ToArray();
            offset += 4 + byteLength;

            if (i < expectedItemCount - 1 && (byteLength & 1) != 0)
            {
                if (offset >= data.Length)
                {
                    throw new S7Exception($"S7 ReadVar item {i} missing 2-byte alignment fill byte.");
                }

                offset += 1;
            }
        }

        return results;
    }

    public static S7Frame BuildWriteVarBatchRequest(
        ushort pduReference,
        IReadOnlyList<S7WriteItem> items,
        int startIndex = 0,
        int? count = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        int itemCount = count ?? (items.Count - startIndex);
        if (itemCount <= 0 || itemCount > 255 || startIndex < 0 || startIndex + itemCount > items.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(count), "Multi-Var Write batch count must be between 1 and 255.");
        }

        int totalDataLen = 0;
        for (int i = 0; i < itemCount; i++)
        {
            S7WriteItem item = items[startIndex + i] ?? throw new ArgumentNullException(nameof(items), "Multi-Var write item cannot be null.");
            item.Validate(nameof(items));
            totalDataLen += 4 + item.Data.Length;
            if (i < itemCount - 1 && (item.Data.Length & 1) != 0)
            {
                totalDataLen += 1;
            }
        }

        ushort paramLength = checked((ushort)(2 + (itemCount * S7ProtocolConstants.S7VarSpecItemSize)));
        ushort dataLength = checked((ushort)totalDataLen);
        byte[] pdu = new byte[S7ProtocolConstants.S7JobHeaderSize + paramLength + dataLength];
        S7PduBuilder.WriteJobHeader(pdu, pduReference, paramLength, dataLength);

        Span<byte> param = pdu.AsSpan(S7ProtocolConstants.S7JobHeaderSize, paramLength);
        param[0] = (byte)S7Function.WriteVar;
        param[1] = (byte)itemCount;

        Span<byte> dataSpan = pdu.AsSpan(S7ProtocolConstants.S7JobHeaderSize + paramLength, dataLength);
        int dataOffset = 0;

        for (int i = 0; i < itemCount; i++)
        {
            S7WriteItem item = items[startIndex + i];
            bool isBit = item.TransportSize == S7TransportSize.Bit;
            ushort specCount = isBit ? (ushort)1 : checked((ushort)item.Data.Length);

            S7PduBuilder.WriteVarSpecItem(
                param.Slice(2 + (i * S7ProtocolConstants.S7VarSpecItemSize), S7ProtocolConstants.S7VarSpecItemSize),
                item.Area,
                item.DbNumber,
                item.ByteOffset,
                item.BitOffset,
                item.TransportSize,
                specCount);

            var dataTransportSize = isBit ? S7DataTransportSize.Bit : S7DataTransportSize.ByteWordDWord;
            ushort encodedLen = isBit ? checked((ushort)item.Data.Length) : checked((ushort)(item.Data.Length * 8));

            dataSpan[dataOffset] = (byte)S7ReturnCode.Reserved;
            dataSpan[dataOffset + 1] = (byte)dataTransportSize;
            BinaryPrimitives.WriteUInt16BigEndian(dataSpan.Slice(dataOffset + 2, 2), encodedLen);
            item.Data.Span.CopyTo(dataSpan.Slice(dataOffset + 4));
            dataOffset += 4 + item.Data.Length;

            if (i < itemCount - 1 && (item.Data.Length & 1) != 0)
            {
                dataSpan[dataOffset] = 0x00;
                dataOffset += 1;
            }
        }

        return S7Frame.CreateCotpData(pdu);
    }

    public static void ParseWriteVarBatchResponse(S7Frame frame, ushort expectedPduReference, int expectedItemCount)
    {
        S7PduParser.ValidateAckData(frame, expectedPduReference, S7Function.WriteVar, out var param, out var data);
        if (param.Length < 2 || param[1] < expectedItemCount)
        {
            throw new S7Exception(
                $"S7 WriteVar multi-item response contained {(param.Length >= 2 ? param[1] : 0)} items, expected {expectedItemCount}.");
        }

        if (data.Length < expectedItemCount)
        {
            throw new S7Exception(
                $"S7 WriteVar multi-item response data length ({data.Length}) is shorter than expected ({expectedItemCount}).");
        }

        for (int i = 0; i < expectedItemCount; i++)
        {
            var returnCode = (S7ReturnCode)data[i];
            if (returnCode != S7ReturnCode.Success)
            {
                throw new S7Exception(
                    $"S7 WriteVar item {i} failed with return code 0x{(byte)returnCode:X2} ({returnCode}).",
                    returnCode: returnCode);
            }
        }
    }
}
