namespace Kable.Gem300.E40;

using System;
using System.Collections.Generic;
using Kable.Gem300.Abstractions;
using Kable.Hsms.Secs2;

/// <summary>
/// Parses individual SECS-II fields for SEMI E40 Stream 16 payloads.
/// </summary>
internal static class E40SecsFieldParser
{
    public static E40MaterialFormat ParseMaterialFormat(SecsItem item, string context)
    {
        if (item.Format == SecsItemFormat.Binary && item.Count >= 1)
        {
            byte code = item.GetBytes()[0];
            if (code is (byte)E40MaterialFormat.Carriers or (byte)E40MaterialFormat.Substrates)
            {
                return (E40MaterialFormat)code;
            }
        }
        else if (SecsItemReader.TryReadUInt32(item, out uint numeric) &&
                 numeric is (uint)E40MaterialFormat.Carriers or (uint)E40MaterialFormat.Substrates)
        {
            return (E40MaterialFormat)numeric;
        }
        else if (item.Format is SecsItemFormat.Ascii or SecsItemFormat.Jis8)
        {
            string text = item.GetString();
            if (string.Equals(text, "CARRIER", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(text, "CARRIERS", StringComparison.OrdinalIgnoreCase))
            {
                return E40MaterialFormat.Carriers;
            }

            if (string.Equals(text, "SUBSTRATE", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(text, "SUBSTRATES", StringComparison.OrdinalIgnoreCase))
            {
                return E40MaterialFormat.Substrates;
            }
        }

        throw new FormatException($"{context} has unsupported material format.");
    }

    public static List<E40MaterialSpec> ParseMaterialList(SecsItem item, E40MaterialFormat mf, string context)
    {
        SecsItem list = SecsItemReader.ReadList(item, context);
        var result = new List<E40MaterialSpec>(list.Count);
        for (int i = 0; i < list.Count; i++)
        {
            SecsItem entry = list[i];
            if (mf == E40MaterialFormat.Substrates && entry.Format is SecsItemFormat.Ascii or SecsItemFormat.Jis8)
            {
                string subId = SecsItemReader.ReadAscii(entry, $"{context}[{i}]", allowEmpty: false);
                result.Add(new E40MaterialSpec(string.Empty, [], subId));
                continue;
            }

            if (entry.Format is SecsItemFormat.Ascii or SecsItemFormat.Jis8)
            {
                string carrierId = SecsItemReader.ReadAscii(entry, $"{context}[{i}]", allowEmpty: false);
                result.Add(new E40MaterialSpec(carrierId, []));
                continue;
            }

            SecsItem carrierEntry = SecsItemReader.ReadList(entry, $"{context}[{i}]", minCount: 1);
            string cid = SecsItemReader.ReadAscii(carrierEntry[0], $"{context}[{i}].CarrierId", allowEmpty: false);
            var slots = new List<byte>();
            if (carrierEntry.Count > 1)
            {
                SecsItem slotList = SecsItemReader.ReadList(carrierEntry[1], $"{context}[{i}].Slots");
                for (int s = 0; s < slotList.Count; s++)
                {
                    slots.Add(SecsItemReader.ReadByte(slotList[s], $"{context}[{i}].Slots[{s}]"));
                }
            }

            result.Add(new E40MaterialSpec(cid, slots));
        }

        return result;
    }

    public static E40RecipeSpec ParseRecipeSpec(SecsItem item, string context)
    {
        if (item.Format is SecsItemFormat.Ascii or SecsItemFormat.Jis8)
        {
            return new E40RecipeSpec(
                E40RecipeMethod.RecipeOnly,
                SecsItemReader.ReadAscii(item, context, allowEmpty: false),
                new Dictionary<string, SecsItem>(StringComparer.OrdinalIgnoreCase));
        }

        SecsItem list = SecsItemReader.ReadList(item, context, minCount: 2);
        byte methodCode = SecsItemReader.ReadByte(list[0], $"{context}.Method");
        E40RecipeMethod method = methodCode == (byte)E40RecipeMethod.RecipeWithVariableTuning
            ? E40RecipeMethod.RecipeWithVariableTuning
            : E40RecipeMethod.RecipeOnly;
        string recipeId = SecsItemReader.ReadAscii(list[1], $"{context}.RecID", allowEmpty: false);
        Dictionary<string, SecsItem> parameters = list.Count > 2
            ? ToDictionary(SecsItemReader.ReadNameValuePairs(list[2], $"{context}.Params"))
            : new Dictionary<string, SecsItem>(StringComparer.OrdinalIgnoreCase);

        return new E40RecipeSpec(method, recipeId, parameters);
    }

    public static bool ParseBoolean(SecsItem item, string context)
    {
        if (item.Format == SecsItemFormat.Boolean && item.Count == 1)
        {
            return item.GetBoolean();
        }

        if (SecsItemReader.TryReadUInt32(item, out uint numeric))
        {
            return numeric != 0;
        }

        throw new FormatException($"{context} expected Boolean item, received {item.Format}.");
    }

    public static E40ProcessJobCommand ParseProcessJobCommand(SecsItem item, string context)
    {
        if (SecsItemReader.TryReadUInt32(item, out uint numeric) &&
            Enum.IsDefined(typeof(E40ProcessJobCommand), (int)numeric))
        {
            return (E40ProcessJobCommand)numeric;
        }

        if (item.Format is SecsItemFormat.Ascii or SecsItemFormat.Jis8)
        {
            string text = item.GetString().Trim();
            if (Enum.TryParse<E40ProcessJobCommand>(text, ignoreCase: true, out E40ProcessJobCommand parsed))
            {
                return parsed;
            }
        }

        throw new FormatException($"{context} has unsupported ProcessJob command.");
    }

    public static string ParseControlCommandName(SecsItem item, string context)
    {
        if (item.Format is SecsItemFormat.Ascii or SecsItemFormat.Jis8)
        {
            return SecsItemReader.ReadAscii(item, context, allowEmpty: false);
        }

        if (SecsItemReader.TryReadUInt32(item, out uint code))
        {
            return code switch
            {
                1 => "Start",
                2 => "Pause",
                3 => "Resume",
                4 => "Stop",
                5 => "Abort",
                6 => "Cancel",
                7 => "Deselect",
                8 => "HOQ",
                _ => throw new FormatException($"{context} has unsupported command code {code}.")
            };
        }

        throw new FormatException($"{context} expected command code or ASCII name.");
    }

    public static Dictionary<string, SecsItem> ToDictionary(List<KeyValuePair<string, SecsItem>> pairs)
    {
        var dict = new Dictionary<string, SecsItem>(pairs.Count, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < pairs.Count; i++)
        {
            dict[pairs[i].Key] = pairs[i].Value;
        }

        return dict;
    }
}
