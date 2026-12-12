namespace Kable.Eda;

using System;
using System.Collections.Generic;
using Kable.Eda.E125;
using Kable.Eda.E134;
using Kable.Gem;
using Kable.Gem.Models;
using Kable.Hsms.Secs2;

internal static class EdaGemMessageDecoder
{
    public static Dictionary<GemId, SecsItem>? DecodeS6F11Variables(IGemEngine engine, SecsItem reportList)
    {
        if (reportList.Format != SecsItemFormat.List || reportList.Count == 0)
        {
            return null;
        }

        Dictionary<GemId, SecsItem> values = [];
        for (int i = 0; i < reportList.Count; i++)
        {
            SecsItem rpt = reportList[i];
            if (rpt.Format != SecsItemFormat.List || rpt.Count < 2 || !GemIdCodec.TryDecode(rpt[0], out GemId rptid))
            {
                continue;
            }

            IReadOnlyList<GemId> vids = engine.Events.GetReportVariableIds(rptid);
            SecsItem valueList = rpt[1];
            if (valueList.Format != SecsItemFormat.List)
            {
                continue;
            }

            int count = Math.Min(vids.Count, valueList.Count);
            for (int v = 0; v < count; v++)
            {
                values[vids[v]] = valueList[v];
            }
        }

        return values.Count > 0 ? values : null;
    }

    public static Dictionary<string, E134ParameterSample> BuildEventSampleMap(
        IGemEngine engine,
        GemId ceid,
        IReadOnlyDictionary<GemId, SecsItem>? dvidOverrides)
    {
        Dictionary<string, E134ParameterSample> map = new(StringComparer.Ordinal);
        IReadOnlyList<GemId> rptIds = engine.Events.GetLinkedReportIds(ceid);
        for (int r = 0; r < rptIds.Count; r++)
        {
            IReadOnlyList<GemId> vids = engine.Events.GetReportVariableIds(rptIds[r]);
            for (int v = 0; v < vids.Count; v++)
            {
                GemId vid = vids[v];
                string key = vid.ToString();
                if (dvidOverrides is not null && dvidOverrides.TryGetValue(vid, out SecsItem? over))
                {
                    map[key] = new E134ParameterSample(key, E125ProjectionHelpers.FormatSecsItem(over), over.Format.ToString());
                }
                else if (engine.Variables.TryGetValue(vid, out SecsItem? val) && val is not null)
                {
                    map[key] = new E134ParameterSample(key, E125ProjectionHelpers.FormatSecsItem(val), val.Format.ToString());
                }
            }
        }

        if (dvidOverrides is not null)
        {
            foreach (KeyValuePair<GemId, SecsItem> kvp in dvidOverrides)
            {
                string key = kvp.Key.ToString();
                map[key] = new E134ParameterSample(
                    key,
                    E125ProjectionHelpers.FormatSecsItem(kvp.Value),
                    kvp.Value.Format.ToString());
            }
        }

        return map;
    }

    public static (int Severity, string Message) ResolveAlarmMetadata(IGemEngine engine, GemId alid)
    {
        SecsItem req = GemIdCodec.Encode(alid, engine.Options.Dialect.IdFormat);
        SecsItem s5f6 = engine.Alarms.HandleS5F5(SecsItem.L(req));
        if (s5f6.Format == SecsItemFormat.List && s5f6.Count > 0 && s5f6[0].Format == SecsItemFormat.List && s5f6[0].Count == 3)
        {
            byte alcd = s5f6[0][0].GetBytes()[0];
            string text = s5f6[0][2].GetString();
            return (alcd & 0x7F, string.IsNullOrEmpty(text) ? alid.ToString() : text);
        }

        return (0, alid.ToString());
    }

    public static bool TryResolveVariableId(IGemEngine engine, string parameterId, out GemId id)
    {
        if (GemId.TryParse(parameterId, out id) && engine.Variables.TryGetDefinition(id, out _))
        {
            return true;
        }

        if (engine.Roles.TryGetId(parameterId, out id) && engine.Variables.TryGetDefinition(id, out _))
        {
            return true;
        }

        IReadOnlyList<GemVariableDefinition> defs = engine.Variables.GetDefinitions();
        for (int i = 0; i < defs.Count; i++)
        {
            if (string.Equals(defs[i].Name, parameterId, StringComparison.Ordinal))
            {
                id = defs[i].Id;
                return true;
            }
        }

        id = default;
        return false;
    }
}
