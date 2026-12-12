namespace Kable.Gem.Events;

using System;
using System.Collections.Generic;
using Kable.Gem.Data;
using Kable.Gem.Models;
using Kable.Hsms.Secs2;

/// <summary>
/// Handles SEMI E30 event configuration and report request SECS-II messages (S1F23, S2F33, S2F35, S2F37, S6F15, S6F17, S6F19, S6F21).
/// </summary>
public sealed class GemEventHandlers
{
    private readonly GemEventManager _events;

    public GemEventHandlers(GemEventManager events)
    {
        ArgumentNullException.ThrowIfNull(events);
        _events = events;
    }

    /// <summary>Handles S1F23 (Collection Event Namelist Request) and returns S1F24.</summary>
    public SecsItem HandleS1F23(SecsItem? body)
    {
        GemId[]? requested = null;
        if (body is not null)
        {
            if (body.Format != SecsItemFormat.List)
            {
                throw new FormatException("S1F23 body must be a List of CEIDs.");
            }

            if (body.Count > 0)
            {
                requested = new GemId[body.Count];
                for (int i = 0; i < body.Count; i++)
                {
                    requested[i] = GemIdCodec.Decode(body[i], "S1F23 CEID");
                }
            }
        }

        var entries = _events.GetEventNamelist(requested);
        SecsItem[] items = new SecsItem[entries.Count];
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            GemId idToEncode = entry.Found ? entry.ResolvedId : entry.RequestedId;
            SecsItem[] vidItems = new SecsItem[entry.VariableIds.Count];
            for (int v = 0; v < entry.VariableIds.Count; v++)
            {
                vidItems[v] = GemIdCodec.Encode(entry.VariableIds[v], _events.Dialect.IdFormat);
            }

            items[i] = SecsItem.L(
                GemIdCodec.Encode(idToEncode, _events.Dialect.IdFormat),
                SecsItem.A(entry.Name),
                SecsItem.L(vidItems));
        }

        return SecsItem.L(items);
    }

    /// <summary>Handles S2F33 (Define Report) and returns S2F34 DRACK.</summary>
    public SecsItem HandleS2F33(SecsItem? body)
    {
        if (body is null || body.Format != SecsItemFormat.List || body.Count != 2)
        {
            throw new FormatException("S2F33 body must be a 2-item List <DATAID, Reports>.");
        }

        _ = GemVariableHandlers.ReadDataIdOrThrow(body[0], "S2F33 DATAID");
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

            GemId rptid = GemIdCodec.Decode(entry[0], "S2F33 RPTID");
            SecsItem vidList = entry[1];
            if (vidList.Format != SecsItemFormat.List)
            {
                throw new FormatException("S2F33 VIDs element must be a List.");
            }

            GemId[] vids = new GemId[vidList.Count];
            for (int v = 0; v < vidList.Count; v++)
            {
                vids[v] = GemIdCodec.Decode(vidList[v], "S2F33 VID");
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

        _ = GemVariableHandlers.ReadDataIdOrThrow(body[0], "S2F35 DATAID");
        SecsItem linkList = body[1];
        if (linkList.Format != SecsItemFormat.List)
        {
            throw new FormatException("S2F35 links element must be a List.");
        }

        List<(GemId Ceid, IReadOnlyList<GemId> ReportIds)> links = new(linkList.Count);
        for (int i = 0; i < linkList.Count; i++)
        {
            SecsItem entry = linkList[i];
            if (entry.Format != SecsItemFormat.List || entry.Count != 2)
            {
                throw new FormatException("S2F35 link entry must be a 2-item List <CEID, RPTIDs>.");
            }

            GemId ceid = GemIdCodec.Decode(entry[0], "S2F35 CEID");
            SecsItem rptList = entry[1];
            if (rptList.Format != SecsItemFormat.List)
            {
                throw new FormatException("S2F35 RPTIDs element must be a List.");
            }

            GemId[] rptIds = new GemId[rptList.Count];
            for (int r = 0; r < rptList.Count; r++)
            {
                rptIds[r] = GemIdCodec.Decode(rptList[r], "S2F35 RPTID");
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

        GemId[] ceids = new GemId[ceidList.Count];
        for (int i = 0; i < ceidList.Count; i++)
        {
            ceids[i] = GemIdCodec.Decode(ceidList[i], "S2F37 CEID");
        }

        byte erack = _events.SetEventEnabled(enabled, ceids);
        return SecsItem.B(erack);
    }

    /// <summary>Handles S6F15 (Event Report Request) and returns S6F16.</summary>
    public SecsItem HandleS6F15(SecsItem? body)
    {
        GemId ceid = DecodeRequiredId(body, "S6F15", "CEID");
        return _events.BuildEventReportBody(ceid);
    }

    /// <summary>Handles S6F17 (Annotated Event Report Request) and returns S6F18.</summary>
    public SecsItem HandleS6F17(SecsItem? body)
    {
        GemId ceid = DecodeRequiredId(body, "S6F17", "CEID");
        return _events.BuildAnnotatedEventReportBody(ceid);
    }

    /// <summary>Handles S6F19 (Individual Report Request) and returns S6F20.</summary>
    public SecsItem HandleS6F19(SecsItem? body)
    {
        GemId rptid = DecodeRequiredId(body, "S6F19", "RPTID");
        return _events.BuildIndividualReportBody(rptid, annotated: false);
    }

    /// <summary>Handles S6F21 (Annotated Individual Report Request) and returns S6F22.</summary>
    public SecsItem HandleS6F21(SecsItem? body)
    {
        GemId rptid = DecodeRequiredId(body, "S6F21", "RPTID");
        return _events.BuildIndividualReportBody(rptid, annotated: true);
    }

    private static GemId DecodeRequiredId(SecsItem? body, string messageName, string fieldName)
    {
        if (body is null)
        {
            throw new FormatException($"{messageName} body must contain a {fieldName}.");
        }

        return GemIdCodec.Decode(body, $"{messageName} {fieldName}");
    }
}
