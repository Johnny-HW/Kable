namespace Kable.Gem.Trace;

using System;
using Kable.Gem.Data;
using Kable.Gem.Models;
using Kable.Hsms.Secs2;

/// <summary>
/// Handles SEMI E30 trace initialization SECS-II requests (S2F23/S2F24).
/// </summary>
public sealed class GemTraceHandlers
{
    private readonly GemTraceManager _manager;

    public GemTraceHandlers(GemTraceManager manager)
    {
        _manager = manager ?? throw new ArgumentNullException(nameof(manager));
    }

    /// <summary>Handles S2F23 (Trace Initialize Send) and returns S2F24 <c>TIAACK</c>.</summary>
    public SecsItem HandleS2F23(SecsItem? body)
    {
        if (body is null || body.Format != SecsItemFormat.List || body.Count != 5)
        {
            throw new FormatException("S2F23 body must be a 5-item List <TRID, DSPER, TOTSMP, REPGSZ, SVIDs>.");
        }

        GemId trid = GemIdCodec.Decode(body[0], "S2F23 TRID");

        SecsItem dsperItem = body[1];
        if (dsperItem.Format is not (SecsItemFormat.Ascii or SecsItemFormat.Jis8))
        {
            throw new FormatException("S2F23 DSPER must be an ASCII item.");
        }

        string dsper = dsperItem.GetString();
        uint totalSamples = GemVariableHandlers.ReadUintOrThrow(body[2], "S2F23 TOTSMP");

        if (!TryReadRepgsz(body[3], out uint reportingGroupSize))
        {
            if (totalSamples == 0)
            {
                _ = _manager.CancelTrace(trid);
                return SecsItem.B((byte)GemTraceAck.Ok);
            }

            return SecsItem.B((byte)GemTraceAck.InvalidRepgsz);
        }

        SecsItem svidList = body[4];
        if (svidList.Format != SecsItemFormat.List)
        {
            throw new FormatException("S2F23 SVIDs element must be a List.");
        }

        GemId[] svids = new GemId[svidList.Count];
        for (int i = 0; i < svidList.Count; i++)
        {
            svids[i] = GemIdCodec.Decode(svidList[i], "S2F23 SVID");
        }

        GemTraceAck ack = _manager.InitializeTrace(trid, dsper, totalSamples, reportingGroupSize, svids);
        return SecsItem.B((byte)ack);
    }

    private static bool TryReadRepgsz(SecsItem item, out uint value)
    {
        if (GemVariableHandlers.TryReadUint(item, out value))
        {
            return true;
        }

        if (item.Count == 1 && item.Format is SecsItemFormat.I1 or SecsItemFormat.I2 or SecsItemFormat.I4 or SecsItemFormat.I8 or SecsItemFormat.U8)
        {
            return false;
        }

        throw new FormatException($"S2F23 REPGSZ expected an integer item but received {item.Format}.");
    }
}
