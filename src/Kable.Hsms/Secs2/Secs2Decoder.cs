namespace Kable.Hsms.Secs2;

using System;
using System.Buffers.Binary;
using System.Text;
using Kable.Exceptions;

/// <summary>
/// Decoder for SEMI E5 SECS-II binary payloads.
/// </summary>
public static class Secs2Decoder
{
    public const int DefaultMaxDepth = Secs2Encoder.DefaultMaxDepth;

    public static SecsItem Decode(ReadOnlySpan<byte> data, int maxDepth = DefaultMaxDepth)
    {
        if (maxDepth < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxDepth), "Max depth must be non-negative.");
        }

        if (data.IsEmpty)
        {
            throw new ProtocolViolationException("Cannot decode an empty SECS-II payload.");
        }

        var remaining = data;
        var item = DecodeItem(ref remaining, depth: 0, maxDepth);
        if (!remaining.IsEmpty)
        {
            throw new ProtocolViolationException($"SECS-II payload contains {remaining.Length} unexpected trailing bytes.");
        }

        return item;
    }

    /// <summary>
    /// Decodes a SECS-II payload using zero-copy <see cref="ReadOnlyMemory{T}"/> slicing for Binary, U1, Ascii, and Jis8 items.
    /// </summary>
    public static SecsItem Decode(ReadOnlyMemory<byte> data, int maxDepth = DefaultMaxDepth)
    {
        if (maxDepth < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxDepth), "Max depth must be non-negative.");
        }

        if (data.IsEmpty)
        {
            throw new ProtocolViolationException("Cannot decode an empty SECS-II payload.");
        }

        int offset = 0;
        var item = DecodeItemFromMemory(data, ref offset, depth: 0, maxDepth);
        if (offset < data.Length)
        {
            throw new ProtocolViolationException($"SECS-II payload contains {data.Length - offset} unexpected trailing bytes.");
        }

        return item;
    }

    private static SecsItem DecodeItem(ref ReadOnlySpan<byte> data, int depth, int maxDepth)
    {
        ReadItemHeader(ref data, depth, maxDepth, out var format, out int length);
        if (format == SecsItemFormat.List)
        {
            if (length > data.Length)
            {
                throw new ProtocolViolationException($"SECS-II list declares {length} items with only {data.Length} bytes remaining.");
            }

            var children = length == 0 ? Array.Empty<SecsItem>() : new SecsItem[length];
            for (int i = 0; i < length; i++)
            {
                children[i] = DecodeItem(ref data, depth + 1, maxDepth);
            }

            return new SecsItem(SecsItemFormat.List, children);
        }

        if (length > data.Length)
        {
            throw new ProtocolViolationException($"SECS-II item {format} declares {length} bytes with only {data.Length} bytes remaining.");
        }

        var payload = data.Slice(0, length);
        data = data.Slice(length);
        return DecodeScalarOrArray(format, payload);
    }

    private static SecsItem DecodeItemFromMemory(ReadOnlyMemory<byte> data, ref int offset, int depth, int maxDepth)
    {
        var remaining = data.Span.Slice(offset);
        int startLength = remaining.Length;
        ReadItemHeader(ref remaining, depth, maxDepth, out var format, out int length);
        offset += startLength - remaining.Length;

        if (format == SecsItemFormat.List)
        {
            if (length > data.Length - offset)
            {
                throw new ProtocolViolationException($"SECS-II list declares {length} items with only {data.Length - offset} bytes remaining.");
            }

            var children = length == 0 ? Array.Empty<SecsItem>() : new SecsItem[length];
            for (int i = 0; i < length; i++)
            {
                children[i] = DecodeItemFromMemory(data, ref offset, depth + 1, maxDepth);
            }

            return new SecsItem(SecsItemFormat.List, children);
        }

        if (length > data.Length - offset)
        {
            throw new ProtocolViolationException($"SECS-II item {format} declares {length} bytes with only {data.Length - offset} bytes remaining.");
        }

        var slice = data.Slice(offset, length);
        offset += length;

        return format switch
        {
            SecsItemFormat.Binary => SecsItem.B(slice),
            SecsItemFormat.U1 => new SecsItem(SecsItemFormat.U1, slice),
            SecsItemFormat.Ascii => SecsItem.A(slice),
            SecsItemFormat.Jis8 => SecsItem.Jis8(slice),
            _ => DecodeScalarOrArray(format, slice.Span)
        };
    }

    private static void ReadItemHeader(
        ref ReadOnlySpan<byte> data,
        int depth,
        int maxDepth,
        out SecsItemFormat format,
        out int length)
    {
        if (depth > maxDepth)
        {
            throw new ProtocolViolationException($"SECS-II nesting depth ({depth}) exceeds limit ({maxDepth}).");
        }

        if (data.IsEmpty)
        {
            throw new ProtocolViolationException("Unexpected end of SECS-II payload while reading format byte.");
        }

        byte formatByte = data[0];
        format = (SecsItemFormat)(formatByte & 0xFC);
        int lenBytes = formatByte & 0x03;
        data = data.Slice(1);
        length = ReadLength(ref data, lenBytes);
    }

    private static int ReadLength(ref ReadOnlySpan<byte> data, int lenBytes)
    {
        if (lenBytes is < 1 or > 3)
        {
            throw new ProtocolViolationException($"Illegal SECS-II length-of-length byte count: {lenBytes}.");
        }

        if (data.Length < lenBytes)
        {
            throw new ProtocolViolationException("Unexpected end of SECS-II payload while reading item length.");
        }

        int length = lenBytes switch
        {
            1 => data[0],
            2 => BinaryPrimitives.ReadUInt16BigEndian(data.Slice(0, 2)),
            3 => (data[0] << 16) | (data[1] << 8) | data[2],
            _ => 0
        };

        data = data.Slice(lenBytes);
        return length;
    }

    private static SecsItem DecodeScalarOrArray(SecsItemFormat format, ReadOnlySpan<byte> payload) => format switch
    {
        SecsItemFormat.Binary => SecsItem.B(payload),
        SecsItemFormat.U1 => SecsItem.U1(payload.ToArray()),
        SecsItemFormat.Ascii => SecsItem.A(Encoding.ASCII.GetString(payload)),
        SecsItemFormat.Jis8 => SecsItem.Jis8(Jis8Encoding.GetString(payload)),
        SecsItemFormat.Boolean => DecodeBooleans(payload),
        SecsItemFormat.I1 => DecodeI1(payload),
        SecsItemFormat.I2 => new SecsItem(SecsItemFormat.I2, ReadFixed(payload, format, 2, static s => BinaryPrimitives.ReadInt16BigEndian(s))),
        SecsItemFormat.I4 => new SecsItem(SecsItemFormat.I4, ReadFixed(payload, format, 4, static s => BinaryPrimitives.ReadInt32BigEndian(s))),
        SecsItemFormat.I8 => new SecsItem(SecsItemFormat.I8, ReadFixed(payload, format, 8, static s => BinaryPrimitives.ReadInt64BigEndian(s))),
        SecsItemFormat.U2 => new SecsItem(SecsItemFormat.U2, ReadFixed(payload, format, 2, static s => BinaryPrimitives.ReadUInt16BigEndian(s))),
        SecsItemFormat.U4 => new SecsItem(SecsItemFormat.U4, ReadFixed(payload, format, 4, static s => BinaryPrimitives.ReadUInt32BigEndian(s))),
        SecsItemFormat.U8 => new SecsItem(SecsItemFormat.U8, ReadFixed(payload, format, 8, static s => BinaryPrimitives.ReadUInt64BigEndian(s))),
        SecsItemFormat.F4 => new SecsItem(SecsItemFormat.F4, ReadFixed(payload, format, 4, static s => BinaryPrimitives.ReadSingleBigEndian(s))),
        SecsItemFormat.F8 => new SecsItem(SecsItemFormat.F8, ReadFixed(payload, format, 8, static s => BinaryPrimitives.ReadDoubleBigEndian(s))),
        _ => throw new ProtocolViolationException($"Unknown SECS-II format code: 0x{(byte)format:X2}.")
    };

    private static SecsItem DecodeBooleans(ReadOnlySpan<byte> payload)
    {
        var values = payload.IsEmpty ? Array.Empty<bool>() : new bool[payload.Length];
        for (int i = 0; i < payload.Length; i++)
        {
            values[i] = payload[i] != 0;
        }

        return new SecsItem(SecsItemFormat.Boolean, values);
    }

    private static SecsItem DecodeI1(ReadOnlySpan<byte> payload)
    {
        var values = payload.IsEmpty ? Array.Empty<sbyte>() : new sbyte[payload.Length];
        for (int i = 0; i < payload.Length; i++)
        {
            values[i] = unchecked((sbyte)payload[i]);
        }

        return new SecsItem(SecsItemFormat.I1, values);
    }

    private delegate T SpanReader<out T>(ReadOnlySpan<byte> source);

    private static T[] ReadFixed<T>(
        ReadOnlySpan<byte> payload,
        SecsItemFormat format,
        int elementSize,
        SpanReader<T> readElement)
    {
        if (payload.Length % elementSize != 0)
        {
            throw new ProtocolViolationException(
                $"SECS-II {format} byte length ({payload.Length}) is not a multiple of {elementSize}.");
        }

        int count = payload.Length / elementSize;
        if (count == 0)
        {
            return Array.Empty<T>();
        }

        var result = new T[count];
        for (int i = 0; i < count; i++)
        {
            result[i] = readElement(payload.Slice(i * elementSize, elementSize));
        }

        return result;
    }
}
