namespace Kable.S7;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.S7.Protocol;

public sealed partial class S7Client
{
    public async Task<IReadOnlyList<byte[]>> ReadMultipleVarsAsync(
        IReadOnlyList<S7DataItem> items,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0)
        {
            return [];
        }

        var session = RequireConnectedSession();
        List<S7BatchSlice> batches = S7MultiVarPacker.PackReadBatches(items, _negotiatedPduSize);
        byte[][] results = new byte[items.Count][];

        for (int b = 0; b < batches.Count; b++)
        {
            S7BatchSlice batch = batches[b];
            if (batch.RequiresSingleItemChunking)
            {
                S7DataItem single = items[batch.StartIndex];
                results[batch.StartIndex] = await ReadBytesAsync(
                    single.Area,
                    single.DbNumber,
                    single.ByteOffset,
                    single.Length,
                    ct).ConfigureAwait(false);
                continue;
            }

            ushort pduRef = NextPduReference();
            S7Frame request = S7MultiVarBuilder.BuildReadVarBatchRequest(pduRef, items, batch.StartIndex, batch.Count);
            S7Frame reply = await SendS7RequestAsync(session, request, ct).ConfigureAwait(false);
            byte[][] batchResults = S7MultiVarBuilder.ParseReadVarBatchResponse(reply, pduRef, batch.Count);
            Array.Copy(batchResults, 0, results, batch.StartIndex, batch.Count);
        }

        return results;
    }

    public async Task WriteMultipleVarsAsync(
        IReadOnlyList<S7WriteItem> items,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0)
        {
            return;
        }

        var session = RequireConnectedSession();
        List<S7BatchSlice> batches = S7MultiVarPacker.PackWriteBatches(items, _negotiatedPduSize);

        for (int b = 0; b < batches.Count; b++)
        {
            S7BatchSlice batch = batches[b];
            if (batch.RequiresSingleItemChunking)
            {
                S7WriteItem single = items[batch.StartIndex];
                await WriteBytesAsync(
                    single.Area,
                    single.DbNumber,
                    single.ByteOffset,
                    single.Data,
                    ct).ConfigureAwait(false);
                continue;
            }

            ushort pduRef = NextPduReference();
            S7Frame request = S7MultiVarBuilder.BuildWriteVarBatchRequest(pduRef, items, batch.StartIndex, batch.Count);
            S7Frame reply = await SendS7RequestAsync(session, request, ct).ConfigureAwait(false);
            S7MultiVarBuilder.ParseWriteVarBatchResponse(reply, pduRef, batch.Count);
        }
    }
}
