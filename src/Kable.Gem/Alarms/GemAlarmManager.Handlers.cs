namespace Kable.Gem.Alarms;

using System;
using System.Collections.Generic;
using Kable.Gem.Models;
using Kable.Hsms.Secs2;

public sealed partial class GemAlarmManager
{
    /// <summary>Handles S5F3 (Enable/Disable Alarm Send) and returns S5F4 ACKC5 (0=OK, 1=Error).</summary>
    public SecsItem HandleS5F3(SecsItem? body)
    {
        if (body is null || body.Format != SecsItemFormat.List || body.Count != 2)
        {
            throw new FormatException("S5F3 body must be a 2-item List <ALED, ALID>.");
        }

        SecsItem aledItem = body[0];
        if (aledItem.Format is not (SecsItemFormat.Binary or SecsItemFormat.U1) || aledItem.Count != 1)
        {
            throw new FormatException("S5F3 ALED must be a 1-byte Binary/U1 item.");
        }

        bool enable = (aledItem.GetBytes()[0] & 0x80) != 0;
        SecsItem alidItem = body[1];
        bool allAlarms = alidItem.Count == 0;
        GemId targetAlid = default;

        if (!allAlarms)
        {
            targetAlid = GemIdCodec.Decode(alidItem, "S5F3 ALID");
            allAlarms = targetAlid.IsNumeric && targetAlid.NumericValue == 0;
        }

        lock (_sync)
        {
            if (allAlarms)
            {
                foreach (AlarmEntry entry in _alarms.Values)
                {
                    entry.Enabled = enable;
                }

                return SecsItem.B(0);
            }

            GemId resolved = ResolveAlarmLocked(targetAlid);
            if (!_alarms.TryGetValue(resolved, out AlarmEntry? single))
            {
                return SecsItem.B(1);
            }

            single.Enabled = enable;
            return SecsItem.B(0);
        }
    }

    /// <summary>Handles S5F5 (List Alarms Request) and returns S5F6.</summary>
    public SecsItem HandleS5F5(SecsItem? body)
    {
        List<GemId> requestedIds = ParseRequestedAlids(body);
        List<SecsItem> items = [];

        lock (_sync)
        {
            if (requestedIds.Count == 0)
            {
                foreach (GemId id in SortedAlarmIdsLocked())
                {
                    AlarmEntry entry = _alarms[id];
                    items.Add(BuildS5F1Body(entry.Definition, entry.IsSet, _dialect.IdFormat));
                }
            }
            else
            {
                for (int i = 0; i < requestedIds.Count; i++)
                {
                    GemId rawId = requestedIds[i];
                    GemId resolved = ResolveAlarmLocked(rawId);
                    items.Add(_alarms.TryGetValue(resolved, out AlarmEntry? entry)
                        ? BuildS5F1Body(entry.Definition, entry.IsSet, _dialect.IdFormat)
                        : SecsItem.L(SecsItem.B(0), GemIdCodec.Encode(rawId, _dialect.IdFormat), SecsItem.A(string.Empty)));
                }
            }
        }

        return SecsItem.List(items);
    }

    /// <summary>Handles S5F7 (List Enabled Alarms Request) and returns S5F8.</summary>
    public SecsItem HandleS5F7(SecsItem? _ = null)
    {
        List<SecsItem> items = [];
        lock (_sync)
        {
            foreach (GemId id in SortedAlarmIdsLocked())
            {
                AlarmEntry entry = _alarms[id];
                if (entry.Enabled)
                {
                    items.Add(BuildS5F1Body(entry.Definition, entry.IsSet, _dialect.IdFormat));
                }
            }
        }

        return SecsItem.List(items);
    }

    private List<GemId> SortedAlarmIdsLocked()
    {
        List<GemId> ids = [.. _alarms.Keys];
        ids.Sort();
        return ids;
    }

    private static List<GemId> ParseRequestedAlids(SecsItem? body)
    {
        if (body is null || body.Count == 0)
        {
            return [];
        }

        if (body.Format == SecsItemFormat.List)
        {
            List<GemId> listIds = new(body.Count);
            for (int i = 0; i < body.Count; i++)
            {
                listIds.Add(GemIdCodec.Decode(body[i], "S5F5 ALID"));
            }

            return listIds;
        }

        if (body.Format == SecsItemFormat.U4)
        {
            ReadOnlySpan<uint> span = body.GetU4Array();
            List<GemId> u4Ids = new(span.Length);
            for (int i = 0; i < span.Length; i++)
            {
                u4Ids.Add(new GemId(span[i]));
            }

            return u4Ids;
        }

        if (body.Format == SecsItemFormat.U2)
        {
            ReadOnlySpan<ushort> span = body.GetU2Array();
            List<GemId> u2Ids = new(span.Length);
            for (int i = 0; i < span.Length; i++)
            {
                u2Ids.Add(new GemId(span[i]));
            }

            return u2Ids;
        }

        return [GemIdCodec.Decode(body, "S5F5 ALID")];
    }
}
