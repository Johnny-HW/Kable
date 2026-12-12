namespace Kable.Gem.Diagnostics;

using System;
using System.Globalization;
using Kable.Gem.Data;
using Kable.Gem.Models;
using Kable.Hsms.Secs2;

/// <summary>
/// SEMI E5 Multi-Block Grant (<c>GRANT</c>) codes returned by S2F40.
/// </summary>
public enum GemMultiBlockGrant : byte
{
    Ok = 0,
    AlreadyHave = 1,
    NoSpace = 2,
    InvalidDataId = 3,
    Busy = 4
}

/// <summary>
/// Handles SEMI E30 diagnostic and multi-block inquire SECS-II messages (S2F25/26, S2F39/40).
/// </summary>
public sealed class GemDiagnosticHandlers
{
    private readonly GemOptions _options;

    public GemDiagnosticHandlers(GemOptions? options = null)
    {
        _options = options ?? new GemOptions();
    }

    public bool IsMultiBlockBusy { get; set; }

    public Func<uint, ulong, GemMultiBlockGrant>? MultiBlockPolicy { get; set; }

    /// <summary>Handles S2F25 (Loopback Diagnostic Request) and echoes the Binary payload byte-for-byte in S2F26.</summary>
    public SecsItem HandleS2F25(SecsItem? body)
    {
        if (body is null || body.Format != SecsItemFormat.Binary)
        {
            throw new FormatException("S2F25 body must be a Binary item.");
        }

        return SecsItem.B(body.GetMemory());
    }

    /// <summary>Handles S2F39 (Multi-Block Inquire) and returns S2F40 <c>GRANT</c>.</summary>
    public SecsItem HandleS2F39(SecsItem? body)
    {
        if (body is null || body.Format != SecsItemFormat.List || body.Count != 2)
        {
            throw new FormatException("S2F39 body must be a 2-item List <DATAID, DATALENGTH>.");
        }

        SecsItem dataIdItem = body[0];
        if (dataIdItem.Count == 1 &&
            dataIdItem.Format is SecsItemFormat.I1 or SecsItemFormat.I2 or SecsItemFormat.I4 or SecsItemFormat.I8 or SecsItemFormat.U8 &&
            !GemVariableHandlers.TryReadUint(dataIdItem, out _))
        {
            return SecsItem.B((byte)GemMultiBlockGrant.InvalidDataId);
        }

        GemId decodedDataId = GemVariableHandlers.ReadDataIdOrThrow(dataIdItem, "S2F39 DATAID");
        uint dataId;
        if (decodedDataId.IsNumeric)
        {
            dataId = decodedDataId.NumericValue;
        }
        else if (uint.TryParse(decodedDataId.Text, NumberStyles.None, CultureInfo.InvariantCulture, out uint asciiDataId))
        {
            dataId = asciiDataId;
        }
        else
        {
            throw new FormatException($"S2F39 DATAID expected an unsigned integer or numeric ASCII item but received '{decodedDataId.Text}'.");
        }

        if (!TryReadNonNegativeUlong(body[1], out ulong dataLength))
        {
            throw new FormatException($"S2F39 DATALENGTH expected a non-negative integer item but received {body[1].Format}.");
        }

        GemMultiBlockGrant grant = EvaluateGrant(dataId, dataLength);
        return SecsItem.B((byte)grant);
    }

    private GemMultiBlockGrant EvaluateGrant(uint dataId, ulong dataLength)
    {
        if (IsMultiBlockBusy)
        {
            return GemMultiBlockGrant.Busy;
        }

        if (MultiBlockPolicy is not null)
        {
            GemMultiBlockGrant custom = MultiBlockPolicy(dataId, dataLength);
            if (custom != GemMultiBlockGrant.Ok)
            {
                return custom;
            }
        }

        long maxLength = _options.MaxMultiBlockLength;
        if (maxLength < 0 || dataLength > (ulong)maxLength)
        {
            return GemMultiBlockGrant.NoSpace;
        }

        return GemMultiBlockGrant.Ok;
    }

    private static bool TryReadNonNegativeUlong(SecsItem item, out ulong value)
    {
        value = 0;
        if (item.Count != 1)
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
                value = item.GetU8();
                return true;
            case SecsItemFormat.I1:
            {
                sbyte s1 = item.GetI1();
                if (s1 < 0)
                {
                    return false;
                }

                value = (ulong)s1;
                return true;
            }
            case SecsItemFormat.I2:
            {
                short s2 = item.GetI2();
                if (s2 < 0)
                {
                    return false;
                }

                value = (ulong)s2;
                return true;
            }
            case SecsItemFormat.I4:
            {
                int s4 = item.GetI4();
                if (s4 < 0)
                {
                    return false;
                }

                value = (ulong)s4;
                return true;
            }
            case SecsItemFormat.I8:
            {
                long s8 = item.GetI8();
                if (s8 < 0)
                {
                    return false;
                }

                value = (ulong)s8;
                return true;
            }
            default:
                return false;
        }
    }
}
