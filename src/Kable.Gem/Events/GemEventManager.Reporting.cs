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
            SecsItem[] values = new SecsItem[vids.Count];
            for (int v = 0; v < vids.Count; v++)
            {
                GemId vid = vids[v];
                if (dvidOverrides != null && dvidOverrides.TryGetValue(vid, out SecsItem? overrideVal))
                {
                    values[v] = overrideVal;
                }
                else if (_variables.TryGetValue(vid, out SecsItem? regVal) && regVal != null)
                {
                    values[v] = regVal;
                }
                else
                {
                    values[v] = SecsItem.L();
                }
            }

            reportItems[i] = SecsItem.L(GemIdCodec.Encode(rptid, _dialect.IdFormat), SecsItem.L(values));
        }

        return SecsItem.L(
            SecsItem.U4(dataId),
            GemIdCodec.Encode(resolvedCeid, _dialect.IdFormat),
            SecsItem.L(reportItems));
    }

    public async Task<bool> TriggerEventAsync(
        GemId ceid,
        IGemTransport transport,
        IReadOnlyDictionary<GemId, SecsItem>? dvidOverrides = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(transport);
        if (!IsEventEnabled(ceid))
        {
            return false;
        }

        SecsItem body = BuildEventReportBody(ceid, dvidOverrides);
        await transport.SendPrimaryAsync(
            stream: 6,
            function: 11,
            body,
            replyExpected: _dialect.S6F11RequireReply,
            ct).ConfigureAwait(false);
        return true;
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
