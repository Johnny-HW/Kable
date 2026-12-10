namespace Kable.Gem300.E87;

using System;
using System.Collections.Generic;
using Kable.Gem300.Abstractions;
using Kable.Hsms.Secs2;

/// <summary>
/// Encodes and decodes SEMI E87 S3F17/S3F18 (Carrier Action) and S3F25/S3F26 (Port Action) SECS-II payloads.
/// </summary>
internal static class E87SecsCodec
{
    public static E87CarrierActionRequest DecodeS3F17(SecsItem? body)
    {
        SecsItem root = SecsItemReader.ReadList(body, "S3F17", exactCount: 5);
        uint dataId = SecsItemReader.ReadUInt32(root[0], "S3F17 DATAID");
        string action = SecsItemReader.ReadAscii(root[1], "S3F17 CARRIERACTION", allowEmpty: false);
        string carrierId = SecsItemReader.ReadAscii(root[2], "S3F17 CARRIERID");
        byte portId = SecsItemReader.ReadByte(root[3], "S3F17 PTN");
        Dictionary<string, SecsItem> parameters = ToDictionary(SecsItemReader.ReadNameValuePairs(root[4], "S3F17 Params"));

        return new E87CarrierActionRequest(dataId, action, carrierId, portId, parameters);
    }

    public static E87PortActionRequest DecodeS3F25(SecsItem? body)
    {
        SecsItem root = SecsItemReader.ReadList(body, "S3F25", minCount: 3);
        int offset;
        if (root.Count == 3)
        {
            offset = 0;
        }
        else if (root.Count == 4)
        {
            _ = SecsItemReader.ReadUInt32(root[0], "S3F25 DATAID");
            offset = 1;
        }
        else
        {
            throw new FormatException($"S3F25 expected 3 or 4 items, received {root.Count}.");
        }

        string action = SecsItemReader.ReadAscii(root[offset], "S3F25 PORTACTION", allowEmpty: false);
        byte portId = SecsItemReader.ReadByte(root[offset + 1], "S3F25 PTN");
        Dictionary<string, SecsItem> parameters = ToDictionary(SecsItemReader.ReadNameValuePairs(root[offset + 2], "S3F25 Params"));

        return new E87PortActionRequest(action, portId, parameters);
    }

    public static SecsItem EncodeAck(E87ActionResult result)
        => SecsItem.L(SecsItem.U1((byte)result.Caack), SecsItemReader.EncodeErrors(result.Errors));

    public static bool TryParseAccessMode(SecsItem item, out E87AccessMode mode)
    {
        if (SecsItemReader.TryReadUInt32(item, out uint numeric))
        {
            if (numeric == 0)
            {
                mode = E87AccessMode.Manual;
                return true;
            }

            if (numeric == 1)
            {
                mode = E87AccessMode.Auto;
                return true;
            }

            mode = default;
            return false;
        }

        if (item.Format is SecsItemFormat.Ascii or SecsItemFormat.Jis8)
        {
            string text = item.GetString();
            if (string.Equals(text, "MANUAL", StringComparison.OrdinalIgnoreCase))
            {
                mode = E87AccessMode.Manual;
                return true;
            }

            if (string.Equals(text, "AUTO", StringComparison.OrdinalIgnoreCase))
            {
                mode = E87AccessMode.Auto;
                return true;
            }
        }

        mode = default;
        return false;
    }

    public static bool TryParseSlotMap(SecsItem item, out List<E87SlotState> slotMap)
    {
        slotMap = [];
        if (item.Format == SecsItemFormat.List)
        {
            for (int i = 0; i < item.Count; i++)
            {
                if (!SecsItemReader.TryReadUInt32(item[i], out uint code) || code > (uint)E87SlotState.CrossSlotted)
                {
                    return false;
                }

                slotMap.Add((E87SlotState)code);
            }

            return slotMap.Count > 0;
        }

        if (item.Format is SecsItemFormat.U1 or SecsItemFormat.Binary)
        {
            ReadOnlySpan<byte> bytes = item.GetBytes();
            for (int i = 0; i < bytes.Length; i++)
            {
                if (bytes[i] > (byte)E87SlotState.CrossSlotted)
                {
                    return false;
                }

                slotMap.Add((E87SlotState)bytes[i]);
            }

            return slotMap.Count > 0;
        }

        return false;
    }

    public static SecsItem EncodeSlotMap(IReadOnlyList<E87SlotState> slotMap)
    {
        var items = new SecsItem[slotMap.Count];
        for (int i = 0; i < slotMap.Count; i++)
        {
            items[i] = SecsItem.U1((byte)slotMap[i]);
        }

        return SecsItem.L(items);
    }

    private static Dictionary<string, SecsItem> ToDictionary(List<KeyValuePair<string, SecsItem>> pairs)
    {
        var dict = new Dictionary<string, SecsItem>(pairs.Count, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < pairs.Count; i++)
        {
            dict[pairs[i].Key] = pairs[i].Value;
        }

        return dict;
    }
}
