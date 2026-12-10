namespace Kable.S7.Protocol;

using System;
using System.Collections.Generic;

internal static class S7MultiVarPacker
{
    private const int ReadRequestFixedOverhead = S7ProtocolConstants.S7JobHeaderSize + 2;
    private const int ReadResponseFixedOverhead = S7ProtocolConstants.S7AckDataHeaderSize + 2;
    private const int WriteRequestFixedOverhead = S7ProtocolConstants.S7JobHeaderSize + 2;
    private const int WriteResponseFixedOverhead = S7ProtocolConstants.S7AckDataHeaderSize + 2;

    public static List<S7BatchSlice> PackReadBatches(IReadOnlyList<S7DataItem> items, ushort pduSize)
    {
        var batches = new List<S7BatchSlice>();
        int start = 0;
        int count = 0;
        int responseDataLen = 0;
        bool lastOdd = false;

        for (int i = 0; i < items.Count; i++)
        {
            S7DataItem item = items[i] ?? throw new ArgumentNullException(nameof(items), "Multi-Var read item cannot be null.");
            item.Validate(nameof(items));

            int itemBytes = item.TransportSize == S7TransportSize.Bit ? 1 : item.Length;
            bool singleFits = (ReadRequestFixedOverhead + S7ProtocolConstants.S7VarSpecItemSize <= pduSize)
                && (ReadResponseFixedOverhead + 4 + itemBytes <= pduSize);

            if (!singleFits)
            {
                FlushCurrentBatch(batches, start, ref count, ref responseDataLen, ref lastOdd);
                batches.Add(new S7BatchSlice(i, 1, item.TransportSize != S7TransportSize.Bit));
                start = i + 1;
                continue;
            }

            int nextDataLen = count == 0
                ? 4 + itemBytes
                : responseDataLen + (lastOdd ? 1 : 0) + 4 + itemBytes;
            int nextReqSize = ReadRequestFixedOverhead + ((count + 1) * S7ProtocolConstants.S7VarSpecItemSize);
            int nextRespSize = ReadResponseFixedOverhead + nextDataLen;

            if (count > 0 && (count >= 255 || nextReqSize > pduSize || nextRespSize > pduSize))
            {
                batches.Add(new S7BatchSlice(start, count, false));
                start = i;
                count = 1;
                responseDataLen = 4 + itemBytes;
                lastOdd = (itemBytes & 1) != 0;
            }
            else
            {
                count++;
                responseDataLen = nextDataLen;
                lastOdd = (itemBytes & 1) != 0;
            }
        }

        FlushCurrentBatch(batches, start, ref count, ref responseDataLen, ref lastOdd);
        return batches;
    }

    public static List<S7BatchSlice> PackWriteBatches(IReadOnlyList<S7WriteItem> items, ushort pduSize)
    {
        var batches = new List<S7BatchSlice>();
        int start = 0;
        int count = 0;
        int reqDataLen = 0;
        bool lastOdd = false;

        for (int i = 0; i < items.Count; i++)
        {
            S7WriteItem item = items[i] ?? throw new ArgumentNullException(nameof(items), "Multi-Var write item cannot be null.");
            item.Validate(nameof(items));

            int itemBytes = item.Data.Length;
            bool singleFits = (WriteRequestFixedOverhead + S7ProtocolConstants.S7VarSpecItemSize + 4 + itemBytes <= pduSize)
                && (WriteResponseFixedOverhead + 1 <= pduSize);

            if (!singleFits)
            {
                FlushCurrentBatch(batches, start, ref count, ref reqDataLen, ref lastOdd);
                batches.Add(new S7BatchSlice(i, 1, item.TransportSize != S7TransportSize.Bit));
                start = i + 1;
                continue;
            }

            int nextDataLen = count == 0
                ? 4 + itemBytes
                : reqDataLen + (lastOdd ? 1 : 0) + 4 + itemBytes;
            int nextReqSize = WriteRequestFixedOverhead + ((count + 1) * S7ProtocolConstants.S7VarSpecItemSize) + nextDataLen;
            int nextRespSize = WriteResponseFixedOverhead + count + 1;

            if (count > 0 && (count >= 255 || nextReqSize > pduSize || nextRespSize > pduSize))
            {
                batches.Add(new S7BatchSlice(start, count, false));
                start = i;
                count = 1;
                reqDataLen = 4 + itemBytes;
                lastOdd = (itemBytes & 1) != 0;
            }
            else
            {
                count++;
                reqDataLen = nextDataLen;
                lastOdd = (itemBytes & 1) != 0;
            }
        }

        FlushCurrentBatch(batches, start, ref count, ref reqDataLen, ref lastOdd);
        return batches;
    }

    private static void FlushCurrentBatch(
        List<S7BatchSlice> batches,
        int start,
        ref int count,
        ref int dataLen,
        ref bool lastOdd)
    {
        if (count <= 0)
        {
            return;
        }

        batches.Add(new S7BatchSlice(start, count, false));
        count = 0;
        dataLen = 0;
        lastOdd = false;
    }
}
