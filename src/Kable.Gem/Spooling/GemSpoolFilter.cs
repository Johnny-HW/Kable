namespace Kable.Gem.Spooling;

using System;
using System.Collections.Generic;
using Kable.Hsms.Secs2;

internal sealed class GemSpoolFilter
{
    public const byte RspackOk = 0;
    public const byte RspackRejected = 1;
    public const byte StrackSpoolNotAllowed = 1;
    public const byte StrackSecondaryFunction = 4;

    private readonly object _sync = new();
    private Dictionary<byte, HashSet<byte>?> _streamFilters = new();

    public bool ShouldSpool(byte stream, byte function)
    {
        if (stream <= 1 || stream == 9 || function == 0 || (function & 1) == 0)
        {
            return false;
        }

        lock (_sync)
        {
            if (!_streamFilters.TryGetValue(stream, out HashSet<byte>? functions))
            {
                return false;
            }

            return functions == null || functions.Count == 0 || functions.Contains(function);
        }
    }

    public SecsItem HandleS2F43(SecsItem? requestBody)
    {
        if (requestBody is null || requestBody.Format != SecsItemFormat.List)
        {
            throw new FormatException("S2F43 body must be a SECS-II List.");
        }

        var nextFilters = new Dictionary<byte, HashSet<byte>?>();
        var rejected = new List<SecsItem>();

        foreach (SecsItem entry in requestBody.Items)
        {
            if (entry.Format != SecsItemFormat.List || entry.Count != 2)
            {
                throw new FormatException("Each S2F43 stream entry must be a 2-item List.");
            }

            byte streamId = ReadU1OrBinaryByte(entry[0], "STRID");
            SecsItem funcList = entry[1];
            if (funcList.Format != SecsItemFormat.List)
            {
                throw new FormatException("S2F43 function specification must be a SECS-II List.");
            }

            if (streamId <= 1 || streamId == 9 || streamId > 127)
            {
                rejected.Add(SecsItem.L(SecsItem.U1(streamId), SecsItem.U1(StrackSpoolNotAllowed), SecsItem.L()));
                continue;
            }

            ValidateFunctions(streamId, funcList, rejected, nextFilters);
        }

        if (rejected.Count > 0)
        {
            return SecsItem.L(SecsItem.B(RspackRejected), SecsItem.List(rejected));
        }

        lock (_sync)
        {
            _streamFilters = nextFilters;
        }

        return SecsItem.L(SecsItem.B(RspackOk), SecsItem.L());
    }

    public static byte ReadU1OrBinaryByte(SecsItem? item, string fieldName)
    {
        if (item is null)
        {
            throw new FormatException($"Expected {fieldName} item, received null.");
        }

        if (item.Format == SecsItemFormat.U1 && item.Count == 1)
        {
            return item.GetU1();
        }

        if (item.Format == SecsItemFormat.Binary && item.Count == 1)
        {
            return item.GetBytes()[0];
        }

        throw new FormatException($"Expected single-byte U1 or Binary for {fieldName}, received {item.Format}[{item.Count}].");
    }

    private static void ValidateFunctions(
        byte streamId,
        SecsItem funcList,
        List<SecsItem> rejected,
        Dictionary<byte, HashSet<byte>?> nextFilters)
    {
        var badFunctions = new List<SecsItem>();
        HashSet<byte>? allowed = funcList.Count == 0 ? null : new HashSet<byte>();

        foreach (SecsItem funcItem in funcList.Items)
        {
            byte funcId = ReadU1OrBinaryByte(funcItem, "FCNID");
            if (funcId == 0 || (funcId & 1) == 0)
            {
                badFunctions.Add(SecsItem.U1(funcId));
            }
            else
            {
                allowed?.Add(funcId);
            }
        }

        if (badFunctions.Count > 0)
        {
            rejected.Add(SecsItem.L(SecsItem.U1(streamId), SecsItem.U1(StrackSecondaryFunction), SecsItem.List(badFunctions)));
            return;
        }

        if (nextFilters.TryGetValue(streamId, out HashSet<byte>? existing))
        {
            if (existing is null || allowed is null)
            {
                nextFilters[streamId] = null;
            }
            else
            {
                existing.UnionWith(allowed);
            }
        }
        else
        {
            nextFilters[streamId] = allowed;
        }
    }
}
