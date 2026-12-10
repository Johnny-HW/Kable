namespace Kable.Gem300.Abstractions;

using System;
using System.Collections.Generic;
using Kable.Hsms.Secs2;

/// <summary>
/// Shared SECS-II validation and primitive decoding helpers for E39/E87 message codecs.
/// </summary>
internal static class SecsItemReader
{
    public static SecsItem ReadList(SecsItem? item, string context, int? exactCount = null, int? minCount = null)
    {
        if (item is null || item.Format != SecsItemFormat.List)
        {
            throw new FormatException($"{context} must be a List.");
        }

        if (exactCount.HasValue && item.Count != exactCount.Value)
        {
            throw new FormatException($"{context} must be a {exactCount.Value}-item List, received {item.Count}.");
        }

        if (minCount.HasValue && item.Count < minCount.Value)
        {
            throw new FormatException($"{context} must have at least {minCount.Value} items, received {item.Count}.");
        }

        return item;
    }

    public static string ReadAscii(SecsItem item, string context, bool allowEmpty = true)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.Format is not (SecsItemFormat.Ascii or SecsItemFormat.Jis8))
        {
            throw new FormatException($"{context} expected ASCII item, received {item.Format}.");
        }

        string text = item.GetString();
        if (!allowEmpty && string.IsNullOrEmpty(text))
        {
            throw new FormatException($"{context} cannot be empty.");
        }

        return text;
    }

    public static List<string> ReadAsciiList(SecsItem item, string context, bool allowEmptyElement = true)
    {
        SecsItem list = ReadList(item, context);
        var result = new List<string>(list.Count);
        for (int i = 0; i < list.Count; i++)
        {
            result.Add(ReadAscii(list[i], $"{context}[{i}]", allowEmptyElement));
        }

        return result;
    }

    public static uint ReadUInt32(SecsItem item, string context)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!TryReadUInt32(item, out uint value))
        {
            throw new FormatException($"{context} expected unsigned integer item, received {item.Format}.");
        }

        return value;
    }

    public static byte ReadByte(SecsItem item, string context)
    {
        uint value = ReadUInt32(item, context);
        if (value > byte.MaxValue)
        {
            throw new FormatException($"{context} value {value} exceeds byte range.");
        }

        return (byte)value;
    }

    public static bool TryReadUInt32(SecsItem? item, out uint value)
    {
        value = 0;
        if (item is null || item.Count != 1)
        {
            return false;
        }

        switch (item.Format)
        {
            case SecsItemFormat.U1:
                value = item.GetU1();
                return true;
            case SecsItemFormat.U2:
                value = item.GetU2();
                return true;
            case SecsItemFormat.U4:
                value = item.GetU4();
                return true;
            case SecsItemFormat.U8:
            {
                ulong v8 = item.GetU8();
                if (v8 > uint.MaxValue)
                {
                    return false;
                }

                value = (uint)v8;
                return true;
            }
            case SecsItemFormat.I1:
            {
                sbyte s1 = item.GetI1();
                if (s1 < 0)
                {
                    return false;
                }

                value = (uint)s1;
                return true;
            }
            case SecsItemFormat.I2:
            {
                short s2 = item.GetI2();
                if (s2 < 0)
                {
                    return false;
                }

                value = (uint)s2;
                return true;
            }
            case SecsItemFormat.I4:
            {
                int s4 = item.GetI4();
                if (s4 < 0)
                {
                    return false;
                }

                value = (uint)s4;
                return true;
            }
            case SecsItemFormat.I8:
            {
                long s8 = item.GetI8();
                if (s8 < 0 || s8 > uint.MaxValue)
                {
                    return false;
                }

                value = (uint)s8;
                return true;
            }
            default:
                return false;
        }
    }

    public static List<KeyValuePair<string, SecsItem>> ReadNameValuePairs(SecsItem item, string context)
    {
        SecsItem list = ReadList(item, context);
        var pairs = new List<KeyValuePair<string, SecsItem>>(list.Count);
        for (int i = 0; i < list.Count; i++)
        {
            SecsItem entry = ReadList(list[i], $"{context}[{i}]", exactCount: 2);
            string name = ReadAscii(entry[0], $"{context}[{i}].Name", allowEmpty: false);
            pairs.Add(new KeyValuePair<string, SecsItem>(name, entry[1]));
        }

        return pairs;
    }

    public static SecsItem EncodeErrors(IReadOnlyList<Gem300Error> errors)
    {
        if (errors.Count == 0)
        {
            return SecsItem.L();
        }

        var items = new SecsItem[errors.Count];
        for (int i = 0; i < errors.Count; i++)
        {
            items[i] = SecsItem.L(SecsItem.U4(errors[i].Code), SecsItem.A(errors[i].Text));
        }

        return SecsItem.L(items);
    }
}
