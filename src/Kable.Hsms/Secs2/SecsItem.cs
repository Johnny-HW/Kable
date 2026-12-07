namespace Kable.Hsms.Secs2;

using System;
using System.Collections.Generic;

/// <summary>
/// Immutable SEMI E5 SECS-II data item.
/// </summary>
public sealed partial class SecsItem
{
    private readonly object _value;

    public SecsItemFormat Format { get; }

    internal SecsItem(SecsItemFormat format, object value)
    {
        Format = format;
        _value = value;
    }

    /// <summary>Gets child items when <see cref="Format"/> is <see cref="SecsItemFormat.List"/>.</summary>
    public IReadOnlyList<SecsItem> Items
        => Format == SecsItemFormat.List ? (SecsItem[])_value : Array.Empty<SecsItem>();

    /// <summary>Gets the element count (child items for List, characters for Ascii, elements for arrays).</summary>
    public int Count => Format switch
    {
        SecsItemFormat.List => ((SecsItem[])_value).Length,
        SecsItemFormat.Ascii => ((string)_value).Length,
        SecsItemFormat.Binary or SecsItemFormat.U1 => ((byte[])_value).Length,
        SecsItemFormat.Boolean => ((bool[])_value).Length,
        SecsItemFormat.I1 => ((sbyte[])_value).Length,
        SecsItemFormat.I2 => ((short[])_value).Length,
        SecsItemFormat.I4 => ((int[])_value).Length,
        SecsItemFormat.I8 => ((long[])_value).Length,
        SecsItemFormat.U2 => ((ushort[])_value).Length,
        SecsItemFormat.U4 => ((uint[])_value).Length,
        SecsItemFormat.U8 => ((ulong[])_value).Length,
        SecsItemFormat.F4 => ((float[])_value).Length,
        SecsItemFormat.F8 => ((double[])_value).Length,
        _ => 0
    };

    public SecsItem this[int index] => Items[index];

    public string GetString() => RequireValue<string>(SecsItemFormat.Ascii);

    public ReadOnlySpan<byte> GetBytes()
        => Format is SecsItemFormat.Binary or SecsItemFormat.U1
            ? (byte[])_value
            : throw CreateFormatMismatch(SecsItemFormat.Binary);

    public ReadOnlySpan<bool> GetBooleans() => RequireValue<bool[]>(SecsItemFormat.Boolean);
    public bool GetBoolean() => GetFirst(GetBooleans());

    public ReadOnlySpan<sbyte> GetI1Array() => RequireValue<sbyte[]>(SecsItemFormat.I1);
    public sbyte GetI1() => GetFirst(GetI1Array());

    public ReadOnlySpan<short> GetI2Array() => RequireValue<short[]>(SecsItemFormat.I2);
    public short GetI2() => GetFirst(GetI2Array());

    public ReadOnlySpan<int> GetI4Array() => RequireValue<int[]>(SecsItemFormat.I4);
    public int GetI4() => GetFirst(GetI4Array());

    public ReadOnlySpan<long> GetI8Array() => RequireValue<long[]>(SecsItemFormat.I8);
    public long GetI8() => GetFirst(GetI8Array());

    public ReadOnlySpan<byte> GetU1Array() => RequireValue<byte[]>(SecsItemFormat.U1);
    public byte GetU1() => GetFirst(GetU1Array());

    public ReadOnlySpan<ushort> GetU2Array() => RequireValue<ushort[]>(SecsItemFormat.U2);
    public ushort GetU2() => GetFirst(GetU2Array());

    public ReadOnlySpan<uint> GetU4Array() => RequireValue<uint[]>(SecsItemFormat.U4);
    public uint GetU4() => GetFirst(GetU4Array());

    public ReadOnlySpan<ulong> GetU8Array() => RequireValue<ulong[]>(SecsItemFormat.U8);
    public ulong GetU8() => GetFirst(GetU8Array());

    public ReadOnlySpan<float> GetF4Array() => RequireValue<float[]>(SecsItemFormat.F4);
    public float GetF4() => GetFirst(GetF4Array());

    public ReadOnlySpan<double> GetF8Array() => RequireValue<double[]>(SecsItemFormat.F8);
    public double GetF8() => GetFirst(GetF8Array());

    private T RequireValue<T>(SecsItemFormat expected)
    {
        if (Format != expected)
        {
            throw CreateFormatMismatch(expected);
        }

        return (T)_value;
    }

    private InvalidOperationException CreateFormatMismatch(SecsItemFormat expected)
        => new($"Expected SECS-II format {expected} but item is {Format}.");

    private static T GetFirst<T>(ReadOnlySpan<T> span)
    {
        if (span.IsEmpty)
        {
            throw new InvalidOperationException("SECS-II item contains no elements.");
        }

        return span[0];
    }

    public override string ToString() => Format switch
    {
        SecsItemFormat.List => $"<L [{Count}]>",
        SecsItemFormat.Ascii => $"<A \"{GetString()}\">",
        SecsItemFormat.Binary => $"<B [{Count}]>",
        _ => $"<{Format} [{Count}]>"
    };
}
