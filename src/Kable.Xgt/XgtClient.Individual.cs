namespace Kable.Xgt;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Xgt.Protocol;

public sealed partial class XgtClient
{
    public async Task<byte[][]> ReadIndividualAsync(IReadOnlyList<string> variables, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(variables);
        if (variables.Count == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(variables), "At least one variable is required.");
        }

        byte[][] results = new byte[variables.Count][];
        int offset = 0;

        while (offset < variables.Count)
        {
            int count = Math.Min(XgtProtocolConstants.MaxIndividualBlocks, variables.Count - offset);
            string[] batch = new string[count];
            for (int i = 0; i < count; i++)
            {
                batch[i] = variables[offset + i];
            }

            byte[] payload = XgtInstructionBuilder.BuildReadIndividualRequest(batch);
            XgtFrame reply = await SendRequestAsync(payload, ct).ConfigureAwait(false);
            byte[][] blocks = XgtInstructionBuilder.ParseReadResponse(reply.Payload.Span);

            if (blocks.Length != count)
            {
                throw new XgtException(
                    $"XGT individual read returned {blocks.Length} blocks; expected {count} blocks.");
            }

            for (int i = 0; i < count; i++)
            {
                results[offset + i] = blocks[i];
            }

            offset += count;
        }

        return results;
    }

    public async Task WriteIndividualAsync(
        IReadOnlyList<(string Variable, ReadOnlyMemory<byte> Data)> items,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(items), "At least one item is required.");
        }

        int offset = 0;
        while (offset < items.Count)
        {
            int count = Math.Min(XgtProtocolConstants.MaxIndividualBlocks, items.Count - offset);
            var batch = new (string Variable, ReadOnlyMemory<byte> Data)[count];
            for (int i = 0; i < count; i++)
            {
                batch[i] = items[offset + i];
            }

            byte[] payload = XgtInstructionBuilder.BuildWriteIndividualRequest(batch);
            XgtFrame reply = await SendRequestAsync(payload, ct).ConfigureAwait(false);
            XgtInstructionBuilder.ParseWriteResponse(reply.Payload.Span);
            offset += count;
        }
    }
}
