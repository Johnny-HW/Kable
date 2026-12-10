namespace Kable.Gem.Host;

using System;
using System.Collections.Generic;
using Kable.Exceptions;
using Kable.Gem.Models;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;

public sealed partial class GemHostSimulator
{
    private SecsItem BuildIdList(IReadOnlyList<GemId>? ids)
    {
        if (ids is null || ids.Count == 0)
        {
            return SecsItem.L();
        }

        var items = new SecsItem[ids.Count];
        for (int i = 0; i < ids.Count; i++)
        {
            items[i] = GemIdCodec.Encode(ids[i], Dialect.IdFormat);
        }

        return SecsItem.L(items);
    }

    private static IReadOnlyList<GemRemoteCommandParameterAck>? ParseParameterAcks(IReadOnlyList<SecsItem> items)
    {
        if (items.Count == 0)
        {
            return null;
        }

        var acks = new GemRemoteCommandParameterAck[items.Count];
        for (int i = 0; i < items.Count; i++)
        {
            var entry = RequireList(items[i], 2, "S2F42.ParameterAck");
            acks[i] = new GemRemoteCommandParameterAck(entry[0].GetString(), ReadByte(entry[1]));
        }

        return acks;
    }

    private static IReadOnlyList<GemSpoolStreamAck> ParseSpoolStreamAcks(IReadOnlyList<SecsItem> errorList)
    {
        var errors = new GemSpoolStreamAck[errorList.Count];
        for (int i = 0; i < errorList.Count; i++)
        {
            var entry = RequireList(errorList[i], 3, "S2F44.ErrorEntry");
            byte strId = ReadByte(entry[0]);
            byte strAck = ReadByte(entry[1]);
            var fnItems = RequireList(entry[2], 0, "S2F44.Functions").Items;
            byte[] fns = new byte[fnItems.Count];
            for (int j = 0; j < fnItems.Count; j++)
            {
                fns[j] = ReadByte(fnItems[j]);
            }

            errors[i] = new GemSpoolStreamAck(strId, strAck, fns);
        }

        return errors;
    }

    private static SecsItem RequireBody(HsmsMessage message, string name)
        => message.DecodeBody() ?? throw new ProtocolViolationException($"{name} reply is missing SECS-II body.");

    private static SecsItem RequireList(SecsItem? item, int minCount, string name)
    {
        if (item is null || item.Format != SecsItemFormat.List || item.Count < minCount)
        {
            throw new ProtocolViolationException($"{name} expected List with at least {minCount} item(s).");
        }

        return item;
    }

    private static byte ReadByte(SecsItem item) => item.Format switch
    {
        SecsItemFormat.Binary => item.GetBytes()[0],
        SecsItemFormat.U1 => item.GetU1(),
        SecsItemFormat.I1 => checked((byte)item.GetI1()),
        SecsItemFormat.U2 => checked((byte)item.GetU2()),
        SecsItemFormat.U4 => checked((byte)item.GetU4()),
        _ => throw new ProtocolViolationException($"Expected byte-compatible SECS-II item but got {item.Format}.")
    };

    private static uint ReadUInt32(SecsItem item) => item.Format switch
    {
        SecsItemFormat.U4 => item.GetU4(),
        SecsItemFormat.U2 => item.GetU2(),
        SecsItemFormat.U1 => item.GetU1(),
        SecsItemFormat.I4 => checked((uint)item.GetI4()),
        SecsItemFormat.I2 => checked((uint)item.GetI2()),
        SecsItemFormat.I1 => checked((uint)item.GetI1()),
        SecsItemFormat.U8 => checked((uint)item.GetU8()),
        SecsItemFormat.I8 => checked((uint)item.GetI8()),
        _ => throw new ProtocolViolationException($"Expected integer SECS-II item but got {item.Format}.")
    };
}
