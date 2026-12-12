namespace Kable.Gem.Host;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Exceptions;
using Kable.Gem.Diagnostics;
using Kable.Gem.Models;
using Kable.Gem.Trace;
using Kable.Hsms.Secs2;

public sealed partial class GemHostSimulator
{
    public async Task<GemTraceAck> InitializeTraceS2F23Async(
        GemId trid,
        string dsper,
        uint totalSamples,
        uint reportingGroupSize,
        IReadOnlyList<GemId> svids,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(dsper);
        ArgumentNullException.ThrowIfNull(svids);

        var body = SecsItem.L(
            GemIdCodec.Encode(trid, Dialect.IdFormat),
            SecsItem.A(dsper),
            SecsItem.U4(totalSamples),
            SecsItem.U4(reportingGroupSize),
            BuildIdList(svids));
        var reply = await SendRequiredAsync(2, 23, body, ct).ConfigureAwait(false);
        return (GemTraceAck)ReadByte(RequireBody(reply, "S2F24"));
    }

    public async Task<IReadOnlyList<GemHostVariableInfo>> GetDvidNamelistS1F21Async(
        IReadOnlyList<GemId>? dvids = null,
        CancellationToken ct = default)
    {
        var reply = await SendRequiredAsync(1, 21, BuildIdList(dvids), ct).ConfigureAwait(false);
        return ParseVariableNamelist(reply.DecodeBody(), "S1F22");
    }

    public async Task<IReadOnlyList<GemHostEventInfo>> GetCeidNamelistS1F23Async(
        IReadOnlyList<GemId>? ceids = null,
        CancellationToken ct = default)
    {
        var reply = await SendRequiredAsync(1, 23, BuildIdList(ceids), ct).ConfigureAwait(false);
        var items = RequireList(reply.DecodeBody(), 0, "S1F24").Items;
        var result = new GemHostEventInfo[items.Count];
        for (int i = 0; i < items.Count; i++)
        {
            var entry = RequireList(items[i], 3, "S1F24.Entry");
            GemId ceid = GemIdCodec.Decode(entry[0], "S1F24 CEID");
            string name = entry[1].GetString();
            var vidItems = RequireList(entry[2], 0, "S1F24.VIDs").Items;
            var vids = new GemId[vidItems.Count];
            for (int v = 0; v < vidItems.Count; v++)
            {
                vids[v] = GemIdCodec.Decode(vidItems[v], "S1F24 VID");
            }

            result[i] = new GemHostEventInfo(ceid, name, vids);
        }

        return result;
    }

    public async Task<ReadOnlyMemory<byte>> LoopbackS2F25Async(
        ReadOnlyMemory<byte> payload,
        CancellationToken ct = default)
    {
        var reply = await SendRequiredAsync(2, 25, SecsItem.B(payload), ct).ConfigureAwait(false);
        SecsItem body = RequireBody(reply, "S2F26");
        if (body.Format != SecsItemFormat.Binary)
        {
            throw new ProtocolViolationException($"S2F26 expected Binary item but got {body.Format}.");
        }

        return body.GetMemory();
    }

    public async Task<GemMultiBlockGrant> MultiBlockInquireS2F39Async(
        uint dataId,
        ulong dataLength,
        CancellationToken ct = default)
    {
        var body = SecsItem.L(SecsItem.U4(dataId), SecsItem.U8(dataLength));
        var reply = await SendRequiredAsync(2, 39, body, ct).ConfigureAwait(false);
        return (GemMultiBlockGrant)ReadByte(RequireBody(reply, "S2F40"));
    }

    public async Task<GemHostAnnotatedEventReport> RequestAnnotatedEventS6F17Async(
        GemId ceid,
        CancellationToken ct = default)
    {
        var reply = await SendRequiredAsync(6, 17, GemIdCodec.Encode(ceid, Dialect.IdFormat), ct).ConfigureAwait(false);
        return ParseAnnotatedEventReport(reply, "S6F18");
    }

    public async Task<IReadOnlyList<SecsItem>> RequestIndividualReportS6F19Async(
        GemId rptid,
        CancellationToken ct = default)
    {
        var reply = await SendRequiredAsync(6, 19, GemIdCodec.Encode(rptid, Dialect.IdFormat), ct).ConfigureAwait(false);
        return RequireList(reply.DecodeBody(), 0, "S6F20").Items;
    }

    public async Task<IReadOnlyList<GemHostAnnotatedVariable>> RequestAnnotatedIndividualReportS6F21Async(
        GemId rptid,
        CancellationToken ct = default)
    {
        var reply = await SendRequiredAsync(6, 21, GemIdCodec.Encode(rptid, Dialect.IdFormat), ct).ConfigureAwait(false);
        var items = RequireList(reply.DecodeBody(), 0, "S6F22").Items;
        return ParseAnnotatedVariables(items, "S6F22");
    }
}
