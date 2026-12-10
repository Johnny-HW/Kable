namespace Kable.Hsms.Secs2;

using System;
using System.Collections.Generic;
using System.Linq;

public sealed partial class SecsItem
{
    public static SecsItem L(params SecsItem[] items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var copy = new SecsItem[items.Length];
        for (int i = 0; i < items.Length; i++)
        {
            copy[i] = items[i] ?? throw new ArgumentNullException(nameof(items), $"List element at index {i} is null.");
        }

        return new(SecsItemFormat.List, copy);
    }

    public static SecsItem List(IEnumerable<SecsItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return L(items.ToArray());
    }

    public static SecsItem A(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new(SecsItemFormat.Ascii, value);
    }

    public static SecsItem A(ReadOnlyMemory<byte> asciiBytes)
        => new(SecsItemFormat.Ascii, asciiBytes);

    public static SecsItem Jis8(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new(SecsItemFormat.Jis8, value);
    }

    public static SecsItem Jis8(ReadOnlyMemory<byte> jis8Bytes)
        => new(SecsItemFormat.Jis8, jis8Bytes);

    public static SecsItem B(params byte[] value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new(SecsItemFormat.Binary, (byte[])value.Clone());
    }

    public static SecsItem B(ReadOnlySpan<byte> value)
        => new(SecsItemFormat.Binary, value.ToArray());

    public static SecsItem B(ReadOnlyMemory<byte> value)
        => new(SecsItemFormat.Binary, value);

    public static SecsItem Bool(params bool[] values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return new(SecsItemFormat.Boolean, (bool[])values.Clone());
    }

    public static SecsItem I1(params sbyte[] values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return new(SecsItemFormat.I1, (sbyte[])values.Clone());
    }

    public static SecsItem I2(params short[] values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return new(SecsItemFormat.I2, (short[])values.Clone());
    }

    public static SecsItem I4(params int[] values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return new(SecsItemFormat.I4, (int[])values.Clone());
    }

    public static SecsItem I8(params long[] values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return new(SecsItemFormat.I8, (long[])values.Clone());
    }

    public static SecsItem U1(params byte[] values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return new(SecsItemFormat.U1, (byte[])values.Clone());
    }

    public static SecsItem U2(params ushort[] values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return new(SecsItemFormat.U2, (ushort[])values.Clone());
    }

    public static SecsItem U4(params uint[] values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return new(SecsItemFormat.U4, (uint[])values.Clone());
    }

    public static SecsItem U8(params ulong[] values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return new(SecsItemFormat.U8, (ulong[])values.Clone());
    }

    public static SecsItem F4(params float[] values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return new(SecsItemFormat.F4, (float[])values.Clone());
    }

    public static SecsItem F8(params double[] values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return new(SecsItemFormat.F8, (double[])values.Clone());
    }
}
