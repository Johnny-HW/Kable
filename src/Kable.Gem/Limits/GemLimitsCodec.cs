namespace Kable.Gem.Limits;

using System;
using System.Collections.Generic;
using Kable.Gem.Dialects;
using Kable.Gem.Models;
using Kable.Hsms.Secs2;

public sealed partial class GemLimitsManager
{
    private SecsItem BuildVidError(GemId vid, byte lvack, IReadOnlyList<SecsItem> limitErrors)
        => SecsItem.L(GemIdCodec.Encode(vid, _dialect.IdFormat), SecsItem.B(lvack), SecsItem.List(limitErrors));

    private static SecsItem RequireList(SecsItem? item, int minCount, string context)
    {
        if (item is null || item.Format != SecsItemFormat.List || item.Count < minCount)
        {
            throw new FormatException($"{context} requires a SECS-II List with at least {minCount} item(s).");
        }

        return item;
    }

    private static byte ReadLimitId(SecsItem item, string context)
    {
        if (item.Format is not (SecsItemFormat.Binary or SecsItemFormat.U1))
        {
            throw new FormatException($"{context} must be Binary or U1.");
        }

        ReadOnlySpan<byte> bytes = item.GetBytes();
        if (bytes.Length != 1)
        {
            throw new FormatException($"{context} must be 1 byte.");
        }

        return bytes[0];
    }

    private static uint ReadUInt32(SecsItem item, string context)
    {
        long value = item.Format switch
        {
            SecsItemFormat.U1 => item.GetU1(),
            SecsItemFormat.U2 => item.GetU2(),
            SecsItemFormat.U4 => item.GetU4(),
            SecsItemFormat.U8 => checked((long)item.GetU8()),
            SecsItemFormat.I1 => item.GetI1(),
            SecsItemFormat.I2 => item.GetI2(),
            SecsItemFormat.I4 => item.GetI4(),
            SecsItemFormat.I8 => item.GetI8(),
            _ => throw new FormatException($"{context} must be an integer SECS-II item.")
        };

        if (value is < 0 or > uint.MaxValue)
        {
            throw new FormatException($"{context} is out of UInt32 range.");
        }

        return (uint)value;
    }

    private static double? ExtractOptionalDouble(SecsItem? item, string paramName)
    {
        if (item is null)
        {
            return null;
        }

        if (!TryReadDouble(item, out double value) || double.IsNaN(value))
        {
            throw new ArgumentException("Limit deadband must be a numeric SECS-II item.", paramName);
        }

        return value;
    }

    private static bool TryReadDouble(SecsItem item, out double value)
    {
        switch (item.Format)
        {
            case SecsItemFormat.F8: value = item.GetF8(); return true;
            case SecsItemFormat.F4: value = item.GetF4(); return true;
            case SecsItemFormat.I1: value = item.GetI1(); return true;
            case SecsItemFormat.I2: value = item.GetI2(); return true;
            case SecsItemFormat.I4: value = item.GetI4(); return true;
            case SecsItemFormat.I8: value = item.GetI8(); return true;
            case SecsItemFormat.U1: value = item.GetU1(); return true;
            case SecsItemFormat.U2: value = item.GetU2(); return true;
            case SecsItemFormat.U4: value = item.GetU4(); return true;
            case SecsItemFormat.U8: value = item.GetU8(); return true;
            default: value = 0; return false;
        }
    }
}
