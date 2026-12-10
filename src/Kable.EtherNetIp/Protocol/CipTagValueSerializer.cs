namespace Kable.EtherNetIp.Protocol;

using System;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Text;

/// <summary>
/// Encodes and decodes CLR values to and from ODVA/Logix CIP tag data payloads.
/// </summary>
public static class CipTagValueSerializer
{
    public const ushort TypeBool = 0x00C1;
    public const ushort TypeSint = 0x00C2;
    public const ushort TypeInt = 0x00C3;
    public const ushort TypeDint = 0x00C4;
    public const ushort TypeLint = 0x00C5;
    public const ushort TypeUsint = 0x00C6;
    public const ushort TypeUint = 0x00C7;
    public const ushort TypeUdint = 0x00C8;
    public const ushort TypeUlint = 0x00C9;
    public const ushort TypeReal = 0x00CA;
    public const ushort TypeLreal = 0x00CB;
    public const ushort TypeStruct = 0x02A0;
    public const ushort StructHandleString = 0x0FCE;

    public static byte[] Encode<T>(T value, out ushort dataType, out ushort elementCount)
    {
        switch (value)
        {
            case bool b:
                dataType = TypeBool;
                elementCount = 1;
                return [b ? (byte)0x01 : (byte)0x00];
            case sbyte sb:
                dataType = TypeSint;
                elementCount = 1;
                return [unchecked((byte)sb)];
            case byte by:
                dataType = TypeUsint;
                elementCount = 1;
                return [by];
            case short s:
                dataType = TypeInt;
                elementCount = 1;
                return WriteTwo(s);
            case ushort us:
                dataType = TypeUint;
                elementCount = 1;
                return WriteTwo(unchecked((short)us));
            case int i:
                dataType = TypeDint;
                elementCount = 1;
                return WriteFour(i);
            case uint ui:
                dataType = TypeUdint;
                elementCount = 1;
                return WriteFour(unchecked((int)ui));
            case long l:
                dataType = TypeLint;
                elementCount = 1;
                return WriteEight(l);
            case ulong ul:
                dataType = TypeUlint;
                elementCount = 1;
                return WriteEight(unchecked((long)ul));
            case float f:
                dataType = TypeReal;
                elementCount = 1;
                return WriteFour(BitConverter.SingleToInt32Bits(f));
            case double d:
                dataType = TypeLreal;
                elementCount = 1;
                return WriteEight(BitConverter.DoubleToInt64Bits(d));
            case byte[] bytes:
                dataType = TypeUsint;
                elementCount = checked((ushort)bytes.Length);
                return (byte[])bytes.Clone();
            case string text:
                dataType = TypeStruct;
                elementCount = 1;
                return EncodeLogixString(text);
            default:
                throw new NotSupportedException($"Unsupported CIP tag CLR type '{typeof(T).Name}'.");
        }
    }

    public static T Decode<T>(ushort dataType, ReadOnlySpan<byte> valueBytes)
    {
        object? dynamicValue = DecodeDynamic(dataType, valueBytes);
        if (typeof(T) == typeof(byte[]))
        {
            return (T)(object)valueBytes.ToArray();
        }

        if (dynamicValue is T typed)
        {
            return typed;
        }

        if (typeof(T) == typeof(bool) && dynamicValue is IConvertible)
        {
            return (T)(object)(Convert.ToInt64(dynamicValue, System.Globalization.CultureInfo.InvariantCulture) != 0);
        }

        return (T)Convert.ChangeType(dynamicValue!, typeof(T), System.Globalization.CultureInfo.InvariantCulture);
    }

    public static object DecodeDynamic(ushort dataType, ReadOnlySpan<byte> valueBytes) => dataType switch
    {
        TypeBool => RequireBytes(valueBytes, 1)[0] != 0,
        TypeSint => unchecked((sbyte)RequireBytes(valueBytes, 1)[0]),
        TypeInt => BinaryPrimitives.ReadInt16LittleEndian(RequireBytes(valueBytes, 2)),
        TypeDint => BinaryPrimitives.ReadInt32LittleEndian(RequireBytes(valueBytes, 4)),
        TypeLint => BinaryPrimitives.ReadInt64LittleEndian(RequireBytes(valueBytes, 8)),
        TypeUsint => valueBytes.Length == 1 ? valueBytes[0] : valueBytes.ToArray(),
        TypeUint => BinaryPrimitives.ReadUInt16LittleEndian(RequireBytes(valueBytes, 2)),
        TypeUdint => BinaryPrimitives.ReadUInt32LittleEndian(RequireBytes(valueBytes, 4)),
        TypeUlint => BinaryPrimitives.ReadUInt64LittleEndian(RequireBytes(valueBytes, 8)),
        TypeReal => BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(RequireBytes(valueBytes, 4))),
        TypeLreal => BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(RequireBytes(valueBytes, 8))),
        TypeStruct => DecodeStruct(valueBytes),
        _ => valueBytes.ToArray()
    };

    private static object DecodeStruct(ReadOnlySpan<byte> structBytes)
    {
        if (structBytes.Length >= 6)
        {
            ushort handle = BinaryPrimitives.ReadUInt16LittleEndian(structBytes.Slice(0, 2));
            if (handle == StructHandleString)
            {
                int len = BinaryPrimitives.ReadInt32LittleEndian(structBytes.Slice(2, 4));
                if (len >= 0 && 6 + len <= structBytes.Length)
                {
                    return Encoding.UTF8.GetString(structBytes.Slice(6, len));
                }
            }
        }

        return structBytes.ToArray();
    }

    private static byte[] EncodeLogixString(string text)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(text);
        int len = Math.Min(utf8.Length, 82);
        byte[] buf = new byte[2 + 4 + 82];
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(0, 2), StructHandleString);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(2, 4), len);
        utf8.AsSpan(0, len).CopyTo(buf.AsSpan(6));
        return buf;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ReadOnlySpan<byte> RequireBytes(ReadOnlySpan<byte> span, int required)
    {
        if (span.Length < required)
        {
            throw new EtherNetIpException($"CIP tag payload truncated: expected at least {required} bytes, got {span.Length}.");
        }

        return span;
    }

    private static byte[] WriteTwo(short value)
    {
        byte[] buf = new byte[2];
        BinaryPrimitives.WriteInt16LittleEndian(buf, value);
        return buf;
    }

    private static byte[] WriteFour(int value)
    {
        byte[] buf = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(buf, value);
        return buf;
    }

    private static byte[] WriteEight(long value)
    {
        byte[] buf = new byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(buf, value);
        return buf;
    }
}
