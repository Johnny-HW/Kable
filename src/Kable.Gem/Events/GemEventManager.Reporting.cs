namespace Kable.Gem.Events;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Abstractions;
using Kable.Gem.Models;
using Kable.Hsms.Secs2;

public sealed partial class GemEventManager
{
    /// <summary>Builds an S6F11/S6F16 body: &lt;L,3 &lt;U4 DATAID&gt; &lt;CEID&gt; &lt;L reports&gt;&gt;.</summary>
    public SecsItem BuildEventReportBody(GemId ceid, IReadOnlyDictionary<GemId, SecsItem>? dvidOverrides = null)
        => BuildEventReportBodyCore(ceid, dvidOverrides, annotated: false);

    /// <summary>Builds an S6F13/S6F18 annotated event report body: &lt;L,3 &lt;U4 DATAID&gt; &lt;CEID&gt; &lt;L [[RPTID, [[VID, V], ...]], ...]&gt;&gt;.</summary>
    public SecsItem BuildAnnotatedEventReportBody(GemId ceid, IReadOnlyDictionary<GemId, SecsItem>? dvidOverrides = null)
        => BuildEventReportBodyCore(ceid, dvidOverrides, annotated: true);

    /// <summary>Builds an S6F19/S6F20 or S6F21/S6F22 individual report body for <paramref name="rptid"/>.</summary>
    public SecsItem BuildIndividualReportBody(
        GemId rptid,
        bool annotated = false,
        IReadOnlyDictionary<GemId, SecsItem>? dvidOverrides = null)
    {
        List<GemId> vids;
        lock (_sync)
        {
            GemId resolvedRptid = ResolveReportLocked(rptid);
            vids = _reports.TryGetValue(resolvedRptid, out List<GemId>? found) ? [.. found] : [];
        }

        return SecsItem.L(BuildReportValues(vids, dvidOverrides, annotated));
    }

    /// <summary>Returns S1F24 metadata entries for the specified CEIDs (or all registered CEIDs when empty).</summary>
    public IReadOnlyList<(GemId RequestedId, GemId ResolvedId, string Name, IReadOnlyList<GemId> VariableIds, bool Found)> GetEventNamelist(
        IReadOnlyList<GemId>? ceids)
    {
        lock (_sync)
        {
            List<GemId> targets;
            if (ceids is null || ceids.Count == 0)
            {
                targets = [.. _events.Keys];
                targets.Sort();
            }
            else
            {
                targets = new List<GemId>(ceids.Count);
                for (int i = 0; i < ceids.Count; i++)
                {
                    targets.Add(ceids[i]);
                }
            }

            var result = new (GemId, GemId, string, IReadOnlyList<GemId>, bool)[targets.Count];
            for (int i = 0; i < targets.Count; i++)
            {
                GemId rawId = targets[i];
                GemId resolved = ResolveEventLocked(rawId);
                if (!_events.TryGetValue(resolved, out EventEntry? entry))
                {
                    result[i] = (rawId, rawId, string.Empty, Array.Empty<GemId>(), false);
                    continue;
                }

                List<GemId> vids = CollectLinkedVariableIdsLocked(resolved);
                result[i] = (rawId, resolved, entry.Definition.Name, vids, true);
            }

            return result;
        }
    }

    public async Task<bool> TriggerEventAsync(
        GemId ceid,
        IGemTransport transport,
        IReadOnlyDictionary<GemId, SecsItem>? dvidOverrides = null,
        CancellationToken ct = default)
        => await SendEventAsync(ceid, transport, function: 11, annotated: false, dvidOverrides, ct).ConfigureAwait(false);

    /// <summary>Sends an S6F13 annotated event report if <paramref name="ceid"/> is enabled.</summary>
    public Task<bool> SendAnnotatedEventAsync(
        GemId ceid,
        IGemTransport transport,
        IReadOnlyDictionary<GemId, SecsItem>? dvidOverrides = null,
        CancellationToken ct = default)
        => SendEventAsync(ceid, transport, function: 13, annotated: true, dvidOverrides, ct);

    private async Task<bool> SendEventAsync(
        GemId ceid,
        IGemTransport transport,
        byte function,
        bool annotated,
        IReadOnlyDictionary<GemId, SecsItem>? dvidOverrides,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(transport);
        if (!IsEventEnabled(ceid))
        {
            return false;
        }

        SecsItem body = BuildEventReportBodyCore(ceid, dvidOverrides, annotated);
        await transport.SendPrimaryAsync(
            stream: 6,
            function: function,
            body,
            replyExpected: _dialect.S6F11RequireReply,
            ct).ConfigureAwait(false);
        return true;
    }

    private SecsItem BuildEventReportBodyCore(
        GemId ceid,
        IReadOnlyDictionary<GemId, SecsItem>? dvidOverrides,
        bool annotated)
    {
        GemId resolvedCeid;
        List<(GemId Rptid, List<GemId> Vids)> snapshot = [];
        lock (_sync)
        {
            resolvedCeid = ResolveEventLocked(ceid);
            if (_links.TryGetValue(resolvedCeid, out List<GemId>? rptids))
            {
                for (int i = 0; i < rptids.Count; i++)
                {
                    GemId rptid = rptids[i];
                    List<GemId> vids = _reports.TryGetValue(rptid, out List<GemId>? found) ? [.. found] : [];
                    snapshot.Add((rptid, vids));
                }
            }
        }

        uint dataId = unchecked((uint)Interlocked.Increment(ref _nextDataId));
        SecsItem[] reportItems = new SecsItem[snapshot.Count];
        for (int i = 0; i < snapshot.Count; i++)
        {
            (GemId rptid, List<GemId> vids) = snapshot[i];
            SecsItem[] values = BuildReportValues(vids, dvidOverrides, annotated);
            reportItems[i] = SecsItem.L(GemIdCodec.Encode(rptid, _dialect.IdFormat), SecsItem.L(values));
        }

        return SecsItem.L(
            SecsItem.U4(dataId),
            GemIdCodec.Encode(resolvedCeid, _dialect.IdFormat),
            SecsItem.L(reportItems));
    }

    private SecsItem[] BuildReportValues(
        List<GemId> vids,
        IReadOnlyDictionary<GemId, SecsItem>? dvidOverrides,
        bool annotated)
    {
        SecsItem[] values = new SecsItem[vids.Count];
        for (int v = 0; v < vids.Count; v++)
        {
            GemId vid = vids[v];
            SecsItem value = ResolveVariableValue(vid, dvidOverrides);
            values[v] = annotated
                ? SecsItem.L(GemIdCodec.Encode(vid, _dialect.IdFormat), value)
                : value;
        }

        return values;
    }

    private SecsItem ResolveVariableValue(GemId vid, IReadOnlyDictionary<GemId, SecsItem>? dvidOverrides)
    {
        if (dvidOverrides != null && dvidOverrides.TryGetValue(vid, out SecsItem? overrideVal))
        {
            return overrideVal;
        }

        if (_variables.TryGetValue(vid, out SecsItem? regVal) && regVal != null)
        {
            return regVal;
        }

        return SecsItem.L();
    }

    private List<GemId> CollectLinkedVariableIdsLocked(GemId ceid)
    {
        List<GemId> vids = [];
        if (!_links.TryGetValue(ceid, out List<GemId>? rptids))
        {
            return vids;
        }

        for (int r = 0; r < rptids.Count; r++)
        {
            if (!_reports.TryGetValue(rptids[r], out List<GemId>? rptVids))
            {
                continue;
            }

            MergeUnique(vids, rptVids);
        }

        return vids;
    }

    private void DeleteReportLocked(GemId rptid)
    {
        _reports.Remove(rptid);
        foreach (List<GemId> linked in _links.Values)
        {
            linked.RemoveAll(id => id == rptid);
        }
    }

    private GemId ResolveEventLocked(GemId ceid)
        => GemIdCodec.Resolve(ceid, _dialect.IdFormat, id => _events.ContainsKey(id));

    private GemId ResolveReportLocked(GemId rptid)
        => GemIdCodec.Resolve(rptid, _dialect.IdFormat, id => _reports.ContainsKey(id));

    private GemId ResolveVariableId(GemId vid)
        => GemIdCodec.Resolve(vid, _dialect.IdFormat, id => _variables.TryGetDefinition(id, out _));

    private static void MergeUnique(List<GemId> target, List<GemId> additions)
    {
        for (int i = 0; i < additions.Count; i++)
        {
            if (!target.Contains(additions[i]))
            {
                target.Add(additions[i]);
            }
        }
    }
}
