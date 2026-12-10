namespace Kable.Gem.Events;

using System;
using System.Collections.Generic;
using Kable.Gem.Data;
using Kable.Gem.Dialects;
using Kable.Gem.Models;

/// <summary>
/// Manages SEMI E30 Collection Events (CEID), Report definitions (RPTID), and CEID-RPTID links.
/// </summary>
public sealed partial class GemEventManager
{
    private readonly object _sync = new();
    private readonly GemVariableRegistry _variables;
    private readonly GemDialectOptions _dialect;
    private readonly Dictionary<GemId, EventEntry> _events = [];
    private readonly Dictionary<GemId, List<GemId>> _reports = [];
    private readonly Dictionary<GemId, List<GemId>> _links = [];
    private int _nextDataId;

    public GemEventManager(GemVariableRegistry variables, GemDialectOptions? dialect = null)
    {
        ArgumentNullException.ThrowIfNull(variables);
        _variables = variables;
        _dialect = dialect ?? variables.Dialect;
    }

    public GemDialectOptions Dialect => _dialect;

    public void RegisterEvent(GemEventDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        lock (_sync)
        {
            _events[definition.Ceid] = new EventEntry(definition, definition.EnabledByDefault);
        }
    }

    public bool TryGetEvent(GemId ceid, out GemEventDefinition? definition)
    {
        lock (_sync)
        {
            GemId resolved = ResolveEventLocked(ceid);
            if (_events.TryGetValue(resolved, out EventEntry? entry))
            {
                definition = entry.Definition;
                return true;
            }
        }

        definition = null;
        return false;
    }

    public bool IsEventEnabled(GemId ceid)
    {
        lock (_sync)
        {
            GemId resolved = ResolveEventLocked(ceid);
            return _events.TryGetValue(resolved, out EventEntry? entry) && entry.Enabled;
        }
    }

    public IReadOnlyList<GemId> GetEnabledEventIds()
    {
        List<GemId> result = [];
        lock (_sync)
        {
            foreach (KeyValuePair<GemId, EventEntry> kvp in _events)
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

    public IReadOnlyList<GemId> GetReportVariableIds(GemId rptid)
    {
        lock (_sync)
        {
            GemId resolved = ResolveReportLocked(rptid);
            return _reports.TryGetValue(resolved, out List<GemId>? vids) ? [.. vids] : [];
        }
    }

    public IReadOnlyList<GemId> GetLinkedReportIds(GemId ceid)
    {
        lock (_sync)
        {
            GemId resolved = ResolveEventLocked(ceid);
            return _links.TryGetValue(resolved, out List<GemId>? rptids) ? [.. rptids] : [];
        }
    }

    /// <summary>Applies S2F33 report definitions atomically and returns DRACK (0=OK, 3=DuplicateInBatch, 4=InvalidVid).</summary>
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

            HashSet<GemId> seenInBatch = [];
            List<(GemId Rptid, List<GemId> Vids)> resolvedBatch = new(definitions.Count);

            for (int i = 0; i < definitions.Count; i++)
            {
                GemReportDefinition def = definitions[i];
                GemId rptid = ResolveReportLocked(def.Rptid);
                if (!seenInBatch.Add(rptid))
                {
                    return 3;
                }

                if (def.VariableIds.Count == 0)
                {
                    resolvedBatch.Add((rptid, []));
                    continue;
                }

                List<GemId> resolvedVids = new(def.VariableIds.Count);
                for (int v = 0; v < def.VariableIds.Count; v++)
                {
                    GemId vid = ResolveVariableId(def.VariableIds[v]);
                    if (!_variables.TryGetDefinition(vid, out _))
                    {
                        return 4;
                    }

                    resolvedVids.Add(vid);
                }

                resolvedBatch.Add((rptid, resolvedVids));
            }

            for (int i = 0; i < resolvedBatch.Count; i++)
            {
                (GemId rptid, List<GemId> vids) = resolvedBatch[i];
                if (vids.Count == 0)
                {
                    DeleteReportLocked(rptid);
                }
                else if (_dialect.ReportDefinitionPolicy == GemReportDefinitionPolicy.Merge &&
                         _reports.TryGetValue(rptid, out List<GemId>? existing))
                {
                    MergeUnique(existing, vids);
                }
                else
                {
                    _reports[rptid] = vids;
                }
            }
        }

        return 0;
    }

    /// <summary>Applies S2F35 CEID-RPTID links atomically and returns LRACK (0=OK, 3=DuplicateInBatch, 4=NoCeid, 5=NoRptid).</summary>
    public byte LinkEventReports(IReadOnlyList<(GemId Ceid, IReadOnlyList<GemId> ReportIds)> links)
    {
        ArgumentNullException.ThrowIfNull(links);

        lock (_sync)
        {
            if (links.Count == 0)
            {
                _links.Clear();
                return 0;
            }

            HashSet<GemId> seenCeids = [];
            List<(GemId Ceid, List<GemId> Rptids)> resolvedBatch = new(links.Count);

            for (int i = 0; i < links.Count; i++)
            {
                (GemId rawCeid, IReadOnlyList<GemId> reportIds) = links[i];
                GemId ceid = ResolveEventLocked(rawCeid);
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
                    resolvedBatch.Add((ceid, []));
                    continue;
                }

                List<GemId> resolvedRptids = new(reportIds.Count);
                for (int r = 0; r < reportIds.Count; r++)
                {
                    GemId rptid = ResolveReportLocked(reportIds[r]);
                    if (!_reports.ContainsKey(rptid))
                    {
                        return 5;
                    }

                    resolvedRptids.Add(rptid);
                }

                resolvedBatch.Add((ceid, resolvedRptids));
            }

            for (int i = 0; i < resolvedBatch.Count; i++)
            {
                (GemId ceid, List<GemId> rptids) = resolvedBatch[i];
                if (rptids.Count == 0)
                {
                    _links.Remove(ceid);
                }
                else if (_dialect.ReportDefinitionPolicy == GemReportDefinitionPolicy.Merge &&
                         _links.TryGetValue(ceid, out List<GemId>? existing))
                {
                    MergeUnique(existing, rptids);
                }
                else
                {
                    _links[ceid] = rptids;
                }
            }
        }

        return 0;
    }

    /// <summary>Enables or disables specified CEIDs (or all if empty) and returns ERACK (0=OK, 1=NoCeid).</summary>
    public byte SetEventEnabled(bool enabled, IReadOnlyList<GemId> ceids)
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

            List<GemId> resolvedCeids = new(ceids.Count);
            for (int i = 0; i < ceids.Count; i++)
            {
                GemId resolved = ResolveEventLocked(ceids[i]);
                if (!_events.ContainsKey(resolved))
                {
                    return 1;
                }

                resolvedCeids.Add(resolved);
            }

            for (int i = 0; i < resolvedCeids.Count; i++)
            {
                _events[resolvedCeids[i]].Enabled = enabled;
            }
        }

        return 0;
    }

    private sealed class EventEntry(GemEventDefinition definition, bool enabled)
    {
        public GemEventDefinition Definition { get; } = definition;
        public bool Enabled { get; set; } = enabled;
    }
}
