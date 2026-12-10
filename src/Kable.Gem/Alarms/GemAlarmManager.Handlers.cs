namespace Kable.Gem.Alarms;

using System;
using System.Collections.Generic;
using Kable.Gem.Data;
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
        uint targetAlid = 0;

        if (!allAlarms)
        {
            targetAlid = GemVariableHandlers.ReadUintOrThrow(alidItem, "S5F3 ALID");
            allAlarms = targetAlid == 0;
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

            if (!_alarms.TryGetValue(targetAlid, out AlarmEntry? single))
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
        List<uint> requestedIds = ParseRequestedAlids(body);
        List<SecsItem> items = [];

        lock (_sync)
        {
            if (requestedIds.Count == 0)
            {
                foreach (uint id in SortedAlarmIdsLocked())
                {
                    AlarmEntry entry = _alarms[id];
                    items.Add(BuildS5F1Body(entry.Definition, entry.IsSet));
                }
            }
            else
            {
                for (int i = 0; i < requestedIds.Count; i++)
                {
                    uint id = requestedIds[i];
                    items.Add(_alarms.TryGetValue(id, out AlarmEntry? entry)
                        ? BuildS5F1Body(entry.Definition, entry.IsSet)
                        : SecsItem.L(SecsItem.B(0), SecsItem.U4(id), SecsItem.A(string.Empty)));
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
            foreach (uint id in SortedAlarmIdsLocked())
            {
                AlarmEntry entry = _alarms[id];
                if (entry.Enabled)
                {
                    items.Add(BuildS5F1Body(entry.Definition, entry.IsSet));
                }
            }
        }

        return SecsItem.List(items);
    }

    private List<uint> SortedAlarmIdsLocked()
    {
        List<uint> ids = [.. _alarms.Keys];
        ids.Sort();
        return ids;
    }

    private static List<uint> ParseRequestedAlids(SecsItem? body)
    {
        if (body is null || body.Count == 0)
        {
            return [];
        }

        if (body.Format == SecsItemFormat.List)
        {
            List<uint> listIds = new(body.Count);
            for (int i = 0; i < body.Count; i++)
            {
                listIds.Add(GemVariableHandlers.ReadUintOrThrow(body[i], "S5F5 ALID"));
            }

            return listIds;
        }

        if (body.Format == SecsItemFormat.U4)
        {
            ReadOnlySpan<uint> span = body.GetU4Array();
            List<uint> u4Ids = new(span.Length);
            for (int i = 0; i < span.Length; i++)
            {
                u4Ids.Add(span[i]);
            }

            return u4Ids;
        }

        return [GemVariableHandlers.ReadUintOrThrow(body, "S5F5 ALID")];
    }
}
