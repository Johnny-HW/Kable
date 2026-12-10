namespace Kable.Gem.Events;

using System;
using System.Collections.Generic;
using Kable.Gem.Data;
using Kable.Gem.Models;

/// <summary>
/// Manages SEMI E30 Collection Events (CEID), Report definitions (RPTID), and CEID-RPTID links.
/// </summary>
public sealed partial class GemEventManager
{
    private readonly object _sync = new();
    private readonly GemVariableRegistry _variables;
    private readonly Dictionary<uint, EventEntry> _events = [];
    private readonly Dictionary<uint, List<uint>> _reports = [];
    private readonly Dictionary<uint, List<uint>> _links = [];
    private int _nextDataId;

    public GemEventManager(GemVariableRegistry variables)
    {
        ArgumentNullException.ThrowIfNull(variables);
        _variables = variables;
    }

    public void RegisterEvent(GemEventDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        lock (_sync)
        {
            _events[definition.Ceid] = new EventEntry(definition, definition.EnabledByDefault);
        }
    }

    public bool TryGetEvent(uint ceid, out GemEventDefinition? definition)
    {
        lock (_sync)
        {
            if (_events.TryGetValue(ceid, out EventEntry? entry))
            {
                definition = entry.Definition;
                return true;
            }
        }

        definition = null;
        return false;
    }

    public bool IsEventEnabled(uint ceid)
    {
        lock (_sync)
        {
            return _events.TryGetValue(ceid, out EventEntry? entry) && entry.Enabled;
        }
    }

    public IReadOnlyList<uint> GetEnabledEventIds()
    {
        List<uint> result = [];
        lock (_sync)
        {
            foreach (KeyValuePair<uint, EventEntry> kvp in _events)
            {
                if (kvp.Value.Enabled)
                {
                    result.Add(kvp.Key);
                }
            }
        }

        result.Sort();
        return result;
    }

    public IReadOnlyList<uint> GetReportVariableIds(uint rptid)
    {
        lock (_sync)
        {
            return _reports.TryGetValue(rptid, out List<uint>? vids) ? [.. vids] : [];
        }
    }

    public IReadOnlyList<uint> GetLinkedReportIds(uint ceid)
    {
        lock (_sync)
        {
            return _links.TryGetValue(ceid, out List<uint>? rptids) ? [.. rptids] : [];
        }
    }

    /// <summary>Applies S2F33 report definitions atomically and returns DRACK (0=OK, 3=AlreadyDefined, 4=InvalidVid).</summary>
    public byte DefineReports(IReadOnlyList<GemReportDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(definitions);

        lock (_sync)
        {
            if (definitions.Count == 0)
            {
                _reports.Clear();
                _links.Clear();
                return 0;
            }

            HashSet<uint> seenInBatch = [];
            for (int i = 0; i < definitions.Count; i++)
            {
                GemReportDefinition def = definitions[i];
                if (!seenInBatch.Add(def.Rptid))
                {
                    return 3;
                }

                if (def.VariableIds.Count == 0)
                {
                    continue;
                }

                if (_reports.ContainsKey(def.Rptid))
                {
                    return 3;
                }

                for (int v = 0; v < def.VariableIds.Count; v++)
                {
                    if (!_variables.TryGetDefinition(def.VariableIds[v], out _))
                    {
                        return 4;
                    }
                }
            }

            for (int i = 0; i < definitions.Count; i++)
            {
                GemReportDefinition def = definitions[i];
                if (def.VariableIds.Count == 0)
                {
                    DeleteReportLocked(def.Rptid);
                }
                else
                {
                    _reports[def.Rptid] = [.. def.VariableIds];
                }
            }
        }

        return 0;
    }

    /// <summary>Applies S2F35 CEID-RPTID links atomically and returns LRACK (0=OK, 3=AlreadyLinked, 4=NoCeid, 5=NoRptid).</summary>
    public byte LinkEventReports(IReadOnlyList<(uint Ceid, IReadOnlyList<uint> ReportIds)> links)
    {
        ArgumentNullException.ThrowIfNull(links);

        lock (_sync)
        {
            if (links.Count == 0)
            {
                _links.Clear();
                return 0;
            }

            HashSet<uint> seenCeids = [];
            for (int i = 0; i < links.Count; i++)
            {
                (uint ceid, IReadOnlyList<uint> reportIds) = links[i];
                if (!_events.ContainsKey(ceid))
                {
                    return 4;
                }

                if (!seenCeids.Add(ceid))
                {
                    return 3;
                }

                if (reportIds.Count == 0)
                {
                    continue;
                }

                if (_links.TryGetValue(ceid, out List<uint>? existing) && existing.Count > 0)
                {
                    return 3;
                }

                for (int r = 0; r < reportIds.Count; r++)
                {
                    if (!_reports.ContainsKey(reportIds[r]))
                    {
                        return 5;
                    }
                }
            }

            for (int i = 0; i < links.Count; i++)
            {
                (uint ceid, IReadOnlyList<uint> reportIds) = links[i];
                if (reportIds.Count == 0)
                {
                    _links.Remove(ceid);
                }
                else
                {
                    _links[ceid] = [.. reportIds];
                }
            }
        }

        return 0;
    }

    /// <summary>Enables or disables specified CEIDs (or all if empty) and returns ERACK (0=OK, 1=NoCeid).</summary>
    public byte SetEventEnabled(bool enabled, IReadOnlyList<uint> ceids)
    {
        ArgumentNullException.ThrowIfNull(ceids);

        lock (_sync)
        {
            if (ceids.Count == 0)
            {
                foreach (EventEntry entry in _events.Values)
                {
                    entry.Enabled = enabled;
                }

                return 0;
            }

            for (int i = 0; i < ceids.Count; i++)
            {
                if (!_events.ContainsKey(ceids[i]))
                {
                    return 1;
                }
            }

            for (int i = 0; i < ceids.Count; i++)
            {
                _events[ceids[i]].Enabled = enabled;
            }
        }

        return 0;
    }

    private void DeleteReportLocked(uint rptid)
    {
        _reports.Remove(rptid);
        foreach (List<uint> linked in _links.Values)
        {
            linked.RemoveAll(id => id == rptid);
        }
    }

    private sealed class EventEntry(GemEventDefinition definition, bool enabled)
    {
        public GemEventDefinition Definition { get; } = definition;
        public bool Enabled { get; set; } = enabled;
    }
}
