namespace Kable.Gem.Events;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Abstractions;
using Kable.Hsms.Secs2;

public sealed partial class GemEventManager
{
    /// <summary>Builds an S6F11/S6F16 body: &lt;L,3 &lt;U4 DATAID&gt; &lt;U4 CEID&gt; &lt;L reports&gt;&gt;.</summary>
    public SecsItem BuildEventReportBody(uint ceid, IReadOnlyDictionary<uint, SecsItem>? dvidOverrides = null)
    {
        List<(uint Rptid, List<uint> Vids)> snapshot = [];
        lock (_sync)
        {
            if (_links.TryGetValue(ceid, out List<uint>? rptids))
            {
                for (int i = 0; i < rptids.Count; i++)
                {
                    uint rptid = rptids[i];
                    List<uint> vids = _reports.TryGetValue(rptid, out List<uint>? found) ? [.. found] : [];
                    snapshot.Add((rptid, vids));
                }
            }
        }

        uint dataId = unchecked((uint)Interlocked.Increment(ref _nextDataId));
        SecsItem[] reportItems = new SecsItem[snapshot.Count];
        for (int i = 0; i < snapshot.Count; i++)
        {
            (uint rptid, List<uint> vids) = snapshot[i];
            SecsItem[] values = new SecsItem[vids.Count];
            for (int v = 0; v < vids.Count; v++)
            {
                uint vid = vids[v];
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

            reportItems[i] = SecsItem.L(SecsItem.U4(rptid), SecsItem.L(values));
        }

        return SecsItem.L(SecsItem.U4(dataId), SecsItem.U4(ceid), SecsItem.L(reportItems));
    }

    public async Task<bool> TriggerEventAsync(
        uint ceid,
        IGemTransport transport,
        IReadOnlyDictionary<uint, SecsItem>? dvidOverrides = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(transport);
        if (!IsEventEnabled(ceid))
        {
            return false;
        }

        SecsItem body = BuildEventReportBody(ceid, dvidOverrides);
        await transport.SendPrimaryAsync(stream: 6, function: 11, body, replyExpected: true, ct).ConfigureAwait(false);
        return true;
    }
}
