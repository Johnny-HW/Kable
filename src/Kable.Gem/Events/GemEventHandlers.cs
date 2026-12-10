namespace Kable.Gem.Events;

using System;
using System.Collections.Generic;
using Kable.Gem.Data;
using Kable.Gem.Models;
using Kable.Hsms.Secs2;

/// <summary>
/// Handles SEMI E30 event configuration and report request SECS-II messages (S2F33, S2F35, S2F37, S6F15).
/// </summary>
public sealed class GemEventHandlers
{
    private readonly GemEventManager _events;

    public GemEventHandlers(GemEventManager events)
    {
        ArgumentNullException.ThrowIfNull(events);
        _events = events;
    }

    /// <summary>Handles S2F33 (Define Report) and returns S2F34 DRACK.</summary>
    public SecsItem HandleS2F33(SecsItem? body)
    {
        if (body is null || body.Format != SecsItemFormat.List || body.Count != 2)
        {
            throw new FormatException("S2F33 body must be a 2-item List <DATAID, Reports>.");
        }

        _ = GemVariableHandlers.ReadUintOrThrow(body[0], "S2F33 DATAID");
        SecsItem reportList = body[1];
        if (reportList.Format != SecsItemFormat.List)
        {
            throw new FormatException("S2F33 reports element must be a List.");
        }

        List<GemReportDefinition> definitions = new(reportList.Count);
        for (int i = 0; i < reportList.Count; i++)
        {
            SecsItem entry = reportList[i];
            if (entry.Format != SecsItemFormat.List || entry.Count != 2)
            {
                throw new FormatException("S2F33 report entry must be a 2-item List <RPTID, VIDs>.");
            }

            uint rptid = GemVariableHandlers.ReadUintOrThrow(entry[0], "S2F33 RPTID");
            SecsItem vidList = entry[1];
            if (vidList.Format != SecsItemFormat.List)
            {
                throw new FormatException("S2F33 VIDs element must be a List.");
            }

            uint[] vids = new uint[vidList.Count];
            for (int v = 0; v < vidList.Count; v++)
            {
                vids[v] = GemVariableHandlers.ReadUintOrThrow(vidList[v], "S2F33 VID");
            }

            definitions.Add(new GemReportDefinition(rptid, vids));
        }

        byte drack = _events.DefineReports(definitions);
        return SecsItem.B(drack);
    }

    /// <summary>Handles S2F35 (Link Event Report) and returns S2F36 LRACK.</summary>
    public SecsItem HandleS2F35(SecsItem? body)
    {
        if (body is null || body.Format != SecsItemFormat.List || body.Count != 2)
        {
            throw new FormatException("S2F35 body must be a 2-item List <DATAID, Links>.");
        }

        _ = GemVariableHandlers.ReadUintOrThrow(body[0], "S2F35 DATAID");
        SecsItem linkList = body[1];
        if (linkList.Format != SecsItemFormat.List)
        {
            throw new FormatException("S2F35 links element must be a List.");
        }

        List<(uint Ceid, IReadOnlyList<uint> ReportIds)> links = new(linkList.Count);
        for (int i = 0; i < linkList.Count; i++)
        {
            SecsItem entry = linkList[i];
            if (entry.Format != SecsItemFormat.List || entry.Count != 2)
            {
                throw new FormatException("S2F35 link entry must be a 2-item List <CEID, RPTIDs>.");
            }

            uint ceid = GemVariableHandlers.ReadUintOrThrow(entry[0], "S2F35 CEID");
            SecsItem rptList = entry[1];
            if (rptList.Format != SecsItemFormat.List)
            {
                throw new FormatException("S2F35 RPTIDs element must be a List.");
            }

            uint[] rptIds = new uint[rptList.Count];
            for (int r = 0; r < rptList.Count; r++)
            {
                rptIds[r] = GemVariableHandlers.ReadUintOrThrow(rptList[r], "S2F35 RPTID");
            }

            links.Add((ceid, rptIds));
        }

        byte lrack = _events.LinkEventReports(links);
        return SecsItem.B(lrack);
    }

    /// <summary>Handles S2F37 (Enable/Disable Event Report) and returns S2F38 ERACK.</summary>
    public SecsItem HandleS2F37(SecsItem? body)
    {
        if (body is null || body.Format != SecsItemFormat.List || body.Count != 2)
        {
            throw new FormatException("S2F37 body must be a 2-item List <CEED, CEIDs>.");
        }

        SecsItem ceedItem = body[0];
        if (ceedItem.Format != SecsItemFormat.Boolean || ceedItem.Count != 1)
        {
            throw new FormatException("S2F37 CEED must be a single Boolean item.");
        }

        bool enabled = ceedItem.GetBoolean();
        SecsItem ceidList = body[1];
        if (ceidList.Format != SecsItemFormat.List)
        {
            throw new FormatException("S2F37 CEIDs element must be a List.");
        }

        uint[] ceids = new uint[ceidList.Count];
        for (int i = 0; i < ceidList.Count; i++)
        {
            ceids[i] = GemVariableHandlers.ReadUintOrThrow(ceidList[i], "S2F37 CEID");
        }

        byte erack = _events.SetEventEnabled(enabled, ceids);
        return SecsItem.B(erack);
    }

    /// <summary>Handles S6F15 (Event Report Request) and returns S6F16.</summary>
    public SecsItem HandleS6F15(SecsItem? body)
    {
        if (body is null)
        {
            throw new FormatException("S6F15 body must contain a CEID.");
        }

        uint ceid = GemVariableHandlers.ReadUintOrThrow(body, "S6F15 CEID");
        return _events.BuildEventReportBody(ceid);
    }
}
