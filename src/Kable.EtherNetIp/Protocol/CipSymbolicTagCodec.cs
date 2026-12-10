namespace Kable.EtherNetIp.Protocol;

using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

/// <summary>
/// Builds and parses ODVA/Logix CIP symbolic tag paths (0x91 / 0x28..0x2A),
/// Read/Write Tag (0x4C/0x4D), Fragmented Read/Write (0x52/0x53), Multiple Service Packet (0x0A),
/// and Unconnected Send (0x52 to Connection Manager 0x06/0x01).
/// </summary>
public static partial class CipSymbolicTagCodec
{
    public const byte SegmentExtendedSymbol = 0x91;
    public const byte SegmentMember8Bit = 0x28;
    public const byte SegmentMember16Bit = 0x29;
    public const byte SegmentMember32Bit = 0x2A;

    public static byte[] BuildTagEpath(string tagName)
    {
        if (string.IsNullOrWhiteSpace(tagName))
        {
            throw new ArgumentException("Tag name must not be empty.", nameof(tagName));
        }

        var writer = new ArrayBufferWriter<byte>(tagName.Length + 8);
        string[] parts = tagName.Split('.');
        for (int i = 0; i < parts.Length; i++)
        {
            string part = parts[i];
            if (part.Length == 0)
            {
                throw new ArgumentException($"Invalid empty segment in tag path '{tagName}'.", nameof(tagName));
            }

            int bracketStart = part.IndexOf('[', StringComparison.Ordinal);
            string symbol = bracketStart < 0 ? part : part.Substring(0, bracketStart);
            if (symbol.Length > 0)
            {
                WriteSymbolSegment(writer, symbol);
            }
            else if (i == 0)
            {
                throw new ArgumentException($"Tag path '{tagName}' must start with a symbol name.", nameof(tagName));
            }

            if (bracketStart >= 0)
            {
                WriteArrayIndices(writer, part.AsSpan(bracketStart), tagName);
            }
        }

        return writer.WrittenSpan.ToArray();
    }

    public static byte[] BuildReadTagRequest(string tagName, ushort elementCount = 1)
    {
        byte[] epath = BuildTagEpath(tagName);
        byte[] req = new byte[2 + epath.Length + 2];
        req[0] = (byte)CipServiceCode.ReadTag;
        req[1] = checked((byte)(epath.Length / 2));
        epath.CopyTo(req.AsSpan(2));
        BinaryPrimitives.WriteUInt16LittleEndian(req.AsSpan(2 + epath.Length, 2), elementCount);
        return req;
    }

    public static byte[] BuildWriteTagRequest(
        string tagName,
        ushort dataType,
        ushort elementCount,
        ReadOnlySpan<byte> valueBytes)
    {
        byte[] epath = BuildTagEpath(tagName);
        byte[] req = new byte[2 + epath.Length + 4 + valueBytes.Length];
        req[0] = (byte)CipServiceCode.WriteTag;
        req[1] = checked((byte)(epath.Length / 2));
        epath.CopyTo(req.AsSpan(2));
        int offset = 2 + epath.Length;
        BinaryPrimitives.WriteUInt16LittleEndian(req.AsSpan(offset, 2), dataType);
        BinaryPrimitives.WriteUInt16LittleEndian(req.AsSpan(offset + 2, 2), elementCount);
        valueBytes.CopyTo(req.AsSpan(offset + 4));
        return req;
    }

    public static byte[] BuildReadTagFragmentedRequest(string tagName, ushort elementCount, uint byteOffset)
    {
        byte[] epath = BuildTagEpath(tagName);
        byte[] req = new byte[2 + epath.Length + 6];
        req[0] = (byte)CipServiceCode.ReadTagFragmented;
        req[1] = checked((byte)(epath.Length / 2));
        epath.CopyTo(req.AsSpan(2));
        int offset = 2 + epath.Length;
        BinaryPrimitives.WriteUInt16LittleEndian(req.AsSpan(offset, 2), elementCount);
        BinaryPrimitives.WriteUInt32LittleEndian(req.AsSpan(offset + 2, 4), byteOffset);
        return req;
    }

    public static byte[] BuildWriteTagFragmentedRequest(
        string tagName,
        ushort dataType,
        ushort elementCount,
        uint byteOffset,
        ReadOnlySpan<byte> chunkBytes)
    {
        byte[] epath = BuildTagEpath(tagName);
        byte[] req = new byte[2 + epath.Length + 8 + chunkBytes.Length];
        req[0] = (byte)CipServiceCode.WriteTagFragmented;
        req[1] = checked((byte)(epath.Length / 2));
        epath.CopyTo(req.AsSpan(2));
        int offset = 2 + epath.Length;
        BinaryPrimitives.WriteUInt16LittleEndian(req.AsSpan(offset, 2), dataType);
        BinaryPrimitives.WriteUInt16LittleEndian(req.AsSpan(offset + 2, 2), elementCount);
        BinaryPrimitives.WriteUInt32LittleEndian(req.AsSpan(offset + 4, 4), byteOffset);
        chunkBytes.CopyTo(req.AsSpan(offset + 8));
        return req;
    }

    public static ReadOnlySpan<byte> ParseTagReadPayload(ReadOnlySpan<byte> replyData, out ushort dataType)
    {
        if (replyData.Length < 2)
        {
            throw new EtherNetIpException("CIP ReadTag reply is shorter than the 2-byte data type header.");
        }

        dataType = BinaryPrimitives.ReadUInt16LittleEndian(replyData.Slice(0, 2));
        return replyData.Slice(2);
    }

    private static void WriteSymbolSegment(ArrayBufferWriter<byte> writer, string symbol)
    {
        int byteCount = Encoding.ASCII.GetByteCount(symbol);
        if (byteCount > byte.MaxValue)
        {
            throw new ArgumentException($"Symbol segment '{symbol}' exceeds 255 bytes.", nameof(symbol));
        }

        int pad = byteCount & 1;
        var span = writer.GetSpan(2 + byteCount + pad);
        span[0] = SegmentExtendedSymbol;
        span[1] = (byte)byteCount;
        Encoding.ASCII.GetBytes(symbol.AsSpan(), span.Slice(2, byteCount));
        if (pad != 0)
        {
            span[2 + byteCount] = 0x00;
        }

        writer.Advance(2 + byteCount + pad);
    }

    private static void WriteArrayIndices(ArrayBufferWriter<byte> writer, ReadOnlySpan<char> indicesText, string fullTagName)
    {
        int pos = 0;
        while (pos < indicesText.Length)
        {
            if (indicesText[pos] != '[')
            {
                throw new ArgumentException($"Unexpected character in array segment of '{fullTagName}'.", nameof(fullTagName));
            }

            int close = indicesText.Slice(pos + 1).IndexOf(']');
            if (close < 0)
            {
                throw new ArgumentException($"Unclosed '[' in tag path '{fullTagName}'.", nameof(fullTagName));
            }

            var inner = indicesText.Slice(pos + 1, close);
            foreach (var part in inner.ToString().Split(','))
            {
                if (!uint.TryParse(part.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out uint idx))
                {
                    throw new ArgumentException($"Invalid array index '{part}' in tag path '{fullTagName}'.", nameof(fullTagName));
                }

                WriteElementSegment(writer, idx);
            }

            pos += close + 2;
        }
    }

    private static void WriteElementSegment(ArrayBufferWriter<byte> writer, uint index)
    {
        if (index <= byte.MaxValue)
        {
            var span = writer.GetSpan(2);
            span[0] = SegmentMember8Bit;
            span[1] = (byte)index;
            writer.Advance(2);
        }
        else if (index <= ushort.MaxValue)
        {
            var span = writer.GetSpan(4);
            span[0] = SegmentMember16Bit;
            span[1] = 0x00;
            BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(2, 2), (ushort)index);
            writer.Advance(4);
        }
        else
        {
            var span = writer.GetSpan(6);
            span[0] = SegmentMember32Bit;
            span[1] = 0x00;
            BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(2, 4), index);
            writer.Advance(6);
        }
    }
}
