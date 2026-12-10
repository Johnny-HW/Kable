namespace Kable.Hsms.Secs2;

using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using Kable.Exceptions;

/// <summary>
/// Zero-copy <see cref="IBufferWriter{T}"/> encoder for SEMI E5 SECS-II binary payloads.
/// </summary>
public static class Secs2Encoder
{
    public const int DefaultMaxDepth = 64;
    public const int MaxItemLength = 0x00FF_FFFF;

    public static byte[] Encode(SecsItem item, int maxDepth = DefaultMaxDepth)
    {
        ArgumentNullException.ThrowIfNull(item);
        var writer = new ArrayBufferWriter<byte>();
        Encode(item, writer, maxDepth);
        return writer.WrittenSpan.ToArray();
    }

    public static void Encode(SecsItem item, IBufferWriter<byte> output, int maxDepth = DefaultMaxDepth)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(output);
        if (maxDepth < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxDepth), "Max depth must be non-negative.");
        }

        EncodeItem(item, output, depth: 0, maxDepth);
    }

    private static void EncodeItem(SecsItem item, IBufferWriter<byte> output, int depth, int maxDepth)
    {
        if (depth > maxDepth)
        {
            throw new ProtocolViolationException($"SECS-II nesting depth ({depth}) exceeds limit ({maxDepth}).");
        }

        switch (item.Format)
        {
            case SecsItemFormat.List:
                var children = item.Items;
                WriteItemHeader(output, SecsItemFormat.List, children.Count);
                for (int i = 0; i < children.Count; i++)
                {
                    EncodeItem(children[i], output, depth + 1, maxDepth);
                }
                break;

            case SecsItemFormat.Ascii:
            case SecsItemFormat.Jis8:
            case SecsItemFormat.Binary:
            case SecsItemFormat.U1:
            case SecsItemFormat.Boolean:
            case SecsItemFormat.I1:
                EncodeScalarOrByteItem(item, output);
                break;

            case SecsItemFormat.I2:
            case SecsItemFormat.I4:
            case SecsItemFormat.I8:
            case SecsItemFormat.U2:
            case SecsItemFormat.U4:
            case SecsItemFormat.U8:
            case SecsItemFormat.F4:
            case SecsItemFormat.F8:
                EncodeNumericItem(item, output);
                break;

            default:
                throw new ProtocolViolationException($"Unsupported SECS-II format: 0x{(byte)item.Format:X2}.");
        }
    }

    private static void EncodeScalarOrByteItem(SecsItem item, IBufferWriter<byte> output)
    {
        switch (item.Format)
        {
            case SecsItemFormat.Ascii:
                if (item.TryGetRawMemory(out var asciiRaw)) WriteRawItem(output, SecsItemFormat.Ascii, asciiRaw.Span);
                else EncodeAscii(item.GetString(), output);
                break;

            case SecsItemFormat.Jis8:
                if (item.TryGetRawMemory(out var jisRaw)) WriteRawItem(output, SecsItemFormat.Jis8, jisRaw.Span);
                else EncodeJis8(item.GetString(), output);
                break;

            case SecsItemFormat.Binary:
            case SecsItemFormat.U1:
                var bytes = item.GetBytes();
                WriteItemHeader(output, item.Format, bytes.Length);
                if (!bytes.IsEmpty) output.Write(bytes);
                break;

            case SecsItemFormat.Boolean:
                EncodeBooleans(item.GetBooleans(), output);
                break;

            case SecsItemFormat.I1:
                var i1 = item.GetI1Array();
                WriteItemHeader(output, SecsItemFormat.I1, i1.Length);
                if (!i1.IsEmpty) output.Write(MemoryMarshal.AsBytes(i1));
                break;
        }
    }

    private static void EncodeNumericItem(SecsItem item, IBufferWriter<byte> output)
    {
        switch (item.Format)
        {
            case SecsItemFormat.I2:
                WriteFixedElements(item.GetI2Array(), SecsItemFormat.I2, 2, output, static (s, v) => BinaryPrimitives.WriteInt16BigEndian(s, v));
                break;
            case SecsItemFormat.I4:
                WriteFixedElements(item.GetI4Array(), SecsItemFormat.I4, 4, output, static (s, v) => BinaryPrimitives.WriteInt32BigEndian(s, v));
                break;
            case SecsItemFormat.I8:
                WriteFixedElements(item.GetI8Array(), SecsItemFormat.I8, 8, output, static (s, v) => BinaryPrimitives.WriteInt64BigEndian(s, v));
                break;
            case SecsItemFormat.U2:
                WriteFixedElements(item.GetU2Array(), SecsItemFormat.U2, 2, output, static (s, v) => BinaryPrimitives.WriteUInt16BigEndian(s, v));
                break;
            case SecsItemFormat.U4:
                WriteFixedElements(item.GetU4Array(), SecsItemFormat.U4, 4, output, static (s, v) => BinaryPrimitives.WriteUInt32BigEndian(s, v));
                break;
            case SecsItemFormat.U8:
                WriteFixedElements(item.GetU8Array(), SecsItemFormat.U8, 8, output, static (s, v) => BinaryPrimitives.WriteUInt64BigEndian(s, v));
                break;
            case SecsItemFormat.F4:
                WriteFixedElements(item.GetF4Array(), SecsItemFormat.F4, 4, output, static (s, v) => BinaryPrimitives.WriteSingleBigEndian(s, v));
                break;
            case SecsItemFormat.F8:
                WriteFixedElements(item.GetF8Array(), SecsItemFormat.F8, 8, output, static (s, v) => BinaryPrimitives.WriteDoubleBigEndian(s, v));
                break;
        }
    }

    private static void EncodeAscii(string text, IBufferWriter<byte> output)
    {
        int byteCount = Encoding.ASCII.GetByteCount(text);
        WriteItemHeader(output, SecsItemFormat.Ascii, byteCount);
        if (byteCount == 0)
        {
            return;
        }

        var span = output.GetSpan(byteCount);
        Encoding.ASCII.GetBytes(text.AsSpan(), span);
        output.Advance(byteCount);
    }

    private static void EncodeJis8(string text, IBufferWriter<byte> output)
    {
        int byteCount = Jis8Encoding.GetByteCount(text);
        WriteItemHeader(output, SecsItemFormat.Jis8, byteCount);
        if (byteCount == 0)
        {
            return;
        }

        var span = output.GetSpan(byteCount);
        Jis8Encoding.GetBytes(text.AsSpan(), span);
        output.Advance(byteCount);
    }

    private static void WriteRawItem(IBufferWriter<byte> output, SecsItemFormat format, ReadOnlySpan<byte> bytes)
    {
        WriteItemHeader(output, format, bytes.Length);
        if (!bytes.IsEmpty)
        {
            output.Write(bytes);
        }
    }

    private static void EncodeBooleans(ReadOnlySpan<bool> values, IBufferWriter<byte> output)
    {
        WriteItemHeader(output, SecsItemFormat.Boolean, values.Length);
        if (values.IsEmpty)
        {
            return;
        }

        var span = output.GetSpan(values.Length);
        for (int i = 0; i < values.Length; i++)
        {
            span[i] = values[i] ? (byte)0x01 : (byte)0x00;
        }

        output.Advance(values.Length);
    }

    private delegate void SpanWriter<in T>(Span<byte> destination, T value);

    private static void WriteFixedElements<T>(
        ReadOnlySpan<T> values,
        SecsItemFormat format,
        int elementSize,
        IBufferWriter<byte> output,
        SpanWriter<T> writeElement)
    {
        int totalBytes = checked(values.Length * elementSize);
        WriteItemHeader(output, format, totalBytes);
        if (totalBytes == 0)
        {
            return;
        }

        var span = output.GetSpan(totalBytes);
        for (int i = 0; i < values.Length; i++)
        {
            writeElement(span.Slice(i * elementSize, elementSize), values[i]);
        }

        output.Advance(totalBytes);
    }

    private static void WriteItemHeader(IBufferWriter<byte> output, SecsItemFormat format, int length)
    {
        if (length < 0 || length > MaxItemLength)
        {
            throw new ProtocolViolationException($"SECS-II item length ({length}) exceeds 24-bit maximum ({MaxItemLength}).");
        }

        int lenBytes = length <= 0xFF ? 1 : length <= 0xFFFF ? 2 : 3;
        var span = output.GetSpan(1 + lenBytes);
        span[0] = (byte)((byte)format | lenBytes);

        switch (lenBytes)
        {
            case 1:
                span[1] = (byte)length;
                break;
            case 2:
                BinaryPrimitives.WriteUInt16BigEndian(span.Slice(1, 2), (ushort)length);
                break;
            case 3:
                span[1] = (byte)(length >> 16);
                span[2] = (byte)(length >> 8);
                span[3] = (byte)length;
                break;
        }

        output.Advance(1 + lenBytes);
    }
}
