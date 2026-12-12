namespace Kable.Gem.Models;

using System;
using System.Globalization;
using Kable.Gem.Dialects;
using Kable.Hsms.Secs2;

/// <summary>
/// Encodes and decodes <see cref="GemId"/> instances to and from SECS-II <see cref="SecsItem"/> payloads.
/// </summary>
public static class GemIdCodec
{
    public static SecsItem Encode(GemId id, GemIdFormat format)
    {
        if (!id.IsNumeric)
        {
            return SecsItem.A(id.Text ?? string.Empty);
        }

        return format switch
        {
            GemIdFormat.U4 => SecsItem.U4(id.NumericValue),
            GemIdFormat.U2 => id.NumericValue <= ushort.MaxValue
                ? SecsItem.U2((ushort)id.NumericValue)
                : throw new OverflowException($"Numeric GemId {id.NumericValue} exceeds U2 range."),
            GemIdFormat.Ascii => SecsItem.A(id.NumericValue.ToString(CultureInfo.InvariantCulture)),
            GemIdFormat.U1 => id.NumericValue <= byte.MaxValue
                ? SecsItem.U1((byte)id.NumericValue)
                : throw new OverflowException($"Numeric GemId {id.NumericValue} exceeds U1 range."),
            GemIdFormat.I2 => id.NumericValue <= short.MaxValue
                ? SecsItem.I2((short)id.NumericValue)
                : throw new OverflowException($"Numeric GemId {id.NumericValue} exceeds I2 range."),
            GemIdFormat.I4 => id.NumericValue <= int.MaxValue
                ? SecsItem.I4((int)id.NumericValue)
                : throw new OverflowException($"Numeric GemId {id.NumericValue} exceeds I4 range."),
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unsupported GemIdFormat.")
        };
    }

    public static GemId Decode(SecsItem item, string context = "GEM ID")
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!TryDecode(item, out GemId id))
        {
            throw new FormatException($"{context} expected U4/U2/U1/I4/I2/ASCII item but received {item.Format} (Count={item.Count}).");
        }

        return id;
    }

    public static bool TryDecode(SecsItem? item, out GemId id)
    {
        id = default;
        if (item is null)
        {
            return false;
        }

        if (item.Format == SecsItemFormat.Ascii)
        {
            string text = item.GetString();
            if (string.IsNullOrEmpty(text))
            {
                return false;
            }

            id = new GemId(text);
            return true;
        }

        if (item.Count != 1)
        {
            return false;
        }

        switch (item.Format)
        {
            case SecsItemFormat.U4:
                id = new GemId(item.GetU4());
                return true;
            case SecsItemFormat.U2:
                id = new GemId(item.GetU2());
                return true;
            case SecsItemFormat.U1:
                id = new GemId(item.GetU1());
                return true;
            case SecsItemFormat.U8:
            {
                ulong v8 = item.GetU8();
                if (v8 > uint.MaxValue)
                {
                    return false;
                }

                id = new GemId((uint)v8);
                return true;
            }
            case SecsItemFormat.I1:
            {
                sbyte s1 = item.GetI1();
                if (s1 < 0)
                {
                    return false;
                }

                id = new GemId((uint)s1);
                return true;
            }
            case SecsItemFormat.I2:
            {
                short s2 = item.GetI2();
                if (s2 < 0)
                {
                    return false;
                }

                id = new GemId((uint)s2);
                return true;
            }
            case SecsItemFormat.I4:
            {
                int s4 = item.GetI4();
                if (s4 < 0)
                {
                    return false;
                }

                id = new GemId((uint)s4);
                return true;
            }
            case SecsItemFormat.I8:
            {
                long s8 = item.GetI8();
                if (s8 < 0 || s8 > uint.MaxValue)
                {
                    return false;
                }

                id = new GemId((uint)s8);
                return true;
            }
            default:
                return false;
        }
    }

    internal static GemId Resolve(GemId id, GemIdFormat format, Func<GemId, bool> exists)
    {
        if (exists(id))
        {
            return id;
        }

        if (!id.IsNumeric &&
            format == GemIdFormat.Ascii &&
            uint.TryParse(id.Text, NumberStyles.None, CultureInfo.InvariantCulture, out uint numeric))
        {
            var numericId = new GemId(numeric);
            if (exists(numericId))
            {
                return numericId;
            }
        }

        return id;
    }
}
