namespace Kable.Gem300.E39;

using System;
using System.Collections.Generic;
using Kable.Gem300.Abstractions;
using Kable.Hsms.Secs2;

internal sealed record E39GetAttrRequest(
    string ObjectSpecifier,
    string ObjectType,
    IReadOnlyList<string> ObjectIds,
    IReadOnlyList<E39AttributeFilter> Filters,
    IReadOnlyList<string> AttributeNames);

internal sealed record E39SetAttrRequest(
    string ObjectSpecifier,
    string ObjectType,
    IReadOnlyList<string> ObjectIds,
    IReadOnlyList<KeyValuePair<string, SecsItem>> Updates);

internal sealed record E39CreateObjectRequest(
    string ObjectSpecifier,
    string ObjectType,
    IReadOnlyDictionary<string, SecsItem> Attributes);

internal sealed record E39DeleteObjectRequest(
    string ObjectSpecifier,
    string? ObjectType,
    IReadOnlyList<string> ObjectIds,
    IReadOnlyDictionary<string, SecsItem> Attributes);

internal sealed record E39WireActionRequest(
    string ObjectSpecifier,
    string? ObjectType,
    IReadOnlyList<string> ObjectIds,
    string Command,
    IReadOnlyDictionary<string, SecsItem> Parameters,
    bool IsSupervised);

/// <summary>
/// Encodes and decodes SEMI E39 Stream 14 SECS-II request and reply payloads.
/// </summary>
internal static class E39SecsCodec
{
    public static E39GetAttrRequest DecodeS14F1(SecsItem? body)
    {
        SecsItem root = SecsItemReader.ReadList(body, "S14F1", exactCount: 5);
        string objSpec = SecsItemReader.ReadAscii(root[0], "S14F1 OBJSPEC");
        string objType = SecsItemReader.ReadAscii(root[1], "S14F1 OBJTYPE");
        List<string> objIds = SecsItemReader.ReadAsciiList(root[2], "S14F1 OBJIDs");

        SecsItem filterList = SecsItemReader.ReadList(root[3], "S14F1 Filters");
        var filters = new List<E39AttributeFilter>(filterList.Count);
        for (int i = 0; i < filterList.Count; i++)
        {
            SecsItem entry = SecsItemReader.ReadList(filterList[i], $"S14F1 Filter[{i}]", exactCount: 3);
            string attrId = SecsItemReader.ReadAscii(entry[0], $"S14F1 Filter[{i}].ATTRID", allowEmpty: false);
            uint reln = SecsItemReader.ReadUInt32(entry[2], $"S14F1 Filter[{i}].ATTRRELN");
            filters.Add(new E39AttributeFilter(attrId, entry[1], (E39FilterRelation)reln));
        }

        List<string> attrIds = SecsItemReader.ReadAsciiList(root[4], "S14F1 ATTRIDs", allowEmptyElement: false);
        return new E39GetAttrRequest(objSpec, objType, objIds, filters, attrIds);
    }

    public static E39SetAttrRequest DecodeS14F3(SecsItem? body)
    {
        SecsItem root = SecsItemReader.ReadList(body, "S14F3", exactCount: 4);
        string objSpec = SecsItemReader.ReadAscii(root[0], "S14F3 OBJSPEC");
        string objType = SecsItemReader.ReadAscii(root[1], "S14F3 OBJTYPE");
        List<string> objIds = SecsItemReader.ReadAsciiList(root[2], "S14F3 OBJIDs");
        List<KeyValuePair<string, SecsItem>> updates = SecsItemReader.ReadNameValuePairs(root[3], "S14F3 Attributes");
        return new E39SetAttrRequest(objSpec, objType, objIds, updates);
    }

    public static string DecodeS14F5(SecsItem? body)
    {
        if (body is null)
        {
            return string.Empty;
        }

        if (body.Format is SecsItemFormat.Ascii or SecsItemFormat.Jis8)
        {
            return body.GetString();
        }

        SecsItem root = SecsItemReader.ReadList(body, "S14F5");
        return root.Count switch
        {
            0 => string.Empty,
            1 => SecsItemReader.ReadAscii(root[0], "S14F5 OBJSPEC"),
            _ => throw new FormatException($"S14F5 expected 0 or 1 items, received {root.Count}.")
        };
    }

    public static (string ObjectSpecifier, IReadOnlyList<string> ObjectTypes) DecodeS14F7(SecsItem? body)
    {
        SecsItem root = SecsItemReader.ReadList(body, "S14F7", exactCount: 2);
        string objSpec = SecsItemReader.ReadAscii(root[0], "S14F7 OBJSPEC");
        List<string> objTypes = SecsItemReader.ReadAsciiList(root[1], "S14F7 OBJTYPEs", allowEmptyElement: false);
        return (objSpec, objTypes);
    }

    public static E39CreateObjectRequest DecodeS14F9(SecsItem? body)
    {
        SecsItem root = SecsItemReader.ReadList(body, "S14F9", exactCount: 3);
        string objSpec = SecsItemReader.ReadAscii(root[0], "S14F9 OBJSPEC");
        string objType = SecsItemReader.ReadAscii(root[1], "S14F9 OBJTYPE", allowEmpty: false);
        Dictionary<string, SecsItem> attrs = ToDictionary(SecsItemReader.ReadNameValuePairs(root[2], "S14F9 Attributes"));
        return new E39CreateObjectRequest(objSpec, objType, attrs);
    }

    public static E39DeleteObjectRequest DecodeS14F11(SecsItem? body)
    {
        SecsItem root = SecsItemReader.ReadList(body, "S14F11", minCount: 2);
        if (root.Count == 2)
        {
            string objSpec = SecsItemReader.ReadAscii(root[0], "S14F11 OBJSPEC");
            Dictionary<string, SecsItem> attrs = ToDictionary(SecsItemReader.ReadNameValuePairs(root[1], "S14F11 Attributes"));
            return new E39DeleteObjectRequest(objSpec, null, [], attrs);
        }

        if (root.Count == 3)
        {
            string objSpec = SecsItemReader.ReadAscii(root[0], "S14F11 OBJSPEC");
            string objType = SecsItemReader.ReadAscii(root[1], "S14F11 OBJTYPE");
            List<string> objIds = SecsItemReader.ReadAsciiList(root[2], "S14F11 OBJIDs", allowEmptyElement: false);
            return new E39DeleteObjectRequest(objSpec, objType, objIds, new Dictionary<string, SecsItem>(StringComparer.Ordinal));
        }

        throw new FormatException($"S14F11 expected 2 or 3 items, received {root.Count}.");
    }

    public static E39WireActionRequest DecodeS14F13(SecsItem? body)
    {
        SecsItem root = SecsItemReader.ReadList(body, "S14F13", exactCount: 3);
        string objSpec = SecsItemReader.ReadAscii(root[0], "S14F13 OBJSPEC", allowEmpty: false);
        string command = SecsItemReader.ReadAscii(root[1], "S14F13 OBJCMD", allowEmpty: false);
        Dictionary<string, SecsItem> parameters = ToDictionary(SecsItemReader.ReadNameValuePairs(root[2], "S14F13 Params"));
        return new E39WireActionRequest(objSpec, null, [], command, parameters, IsSupervised: false);
    }

    public static E39WireActionRequest DecodeS14F15(SecsItem? body)
    {
        SecsItem root = SecsItemReader.ReadList(body, "S14F15", minCount: 4);
        string objSpec = SecsItemReader.ReadAscii(root[0], "S14F15 OBJSPEC");
        string objType = SecsItemReader.ReadAscii(root[1], "S14F15 OBJTYPE");
        IReadOnlyList<string> objIds = root[2].Format == SecsItemFormat.List
            ? SecsItemReader.ReadAsciiList(root[2], "S14F15 OBJIDs", allowEmptyElement: false)
            : [SecsItemReader.ReadAscii(root[2], "S14F15 OBJID", allowEmpty: false)];

        string command;
        Dictionary<string, SecsItem> parameters;
        if (root.Count == 4)
        {
            SecsItem cmdBlock = SecsItemReader.ReadList(root[3], "S14F15 CommandBlock", exactCount: 2);
            command = SecsItemReader.ReadAscii(cmdBlock[0], "S14F15 OBJCMD", allowEmpty: false);
            parameters = ToDictionary(SecsItemReader.ReadNameValuePairs(cmdBlock[1], "S14F15 Params"));
        }
        else if (root.Count == 5)
        {
            command = SecsItemReader.ReadAscii(root[3], "S14F15 OBJCMD", allowEmpty: false);
            parameters = ToDictionary(SecsItemReader.ReadNameValuePairs(root[4], "S14F15 Params"));
        }
        else
        {
            throw new FormatException($"S14F15 expected 4 or 5 items, received {root.Count}.");
        }

        return new E39WireActionRequest(objSpec, objType, objIds, command, parameters, IsSupervised: true);
    }

    public static SecsItem EncodeObjectAttributeListReply(
        IReadOnlyList<(string ObjectId, IReadOnlyList<KeyValuePair<string, SecsItem>> Attributes)> objects,
        IReadOnlyList<Gem300Error> errors)
    {
        var objectItems = new SecsItem[objects.Count];
        for (int i = 0; i < objects.Count; i++)
        {
            (string objectId, IReadOnlyList<KeyValuePair<string, SecsItem>> attrs) = objects[i];
            objectItems[i] = SecsItem.L(SecsItem.A(objectId), EncodePairs(attrs));
        }

        return SecsItem.L(SecsItem.L(objectItems), EncodeStatus(errors));
    }

    public static SecsItem EncodeS14F6(IReadOnlyList<string> objectTypes, IReadOnlyList<Gem300Error> errors)
    {
        var items = new SecsItem[objectTypes.Count];
        for (int i = 0; i < objectTypes.Count; i++)
        {
            items[i] = SecsItem.A(objectTypes[i]);
        }

        return SecsItem.L(SecsItem.L(items), EncodeStatus(errors));
    }

    public static SecsItem EncodeS14F8(
        IReadOnlyList<(string ObjectType, IReadOnlyList<string> AttributeNames)> typeAttributes,
        IReadOnlyList<Gem300Error> errors)
    {
        var items = new SecsItem[typeAttributes.Count];
        for (int i = 0; i < typeAttributes.Count; i++)
        {
            (string objectType, IReadOnlyList<string> attrNames) = typeAttributes[i];
            var names = new SecsItem[attrNames.Count];
            for (int j = 0; j < attrNames.Count; j++)
            {
                names[j] = SecsItem.A(attrNames[j]);
            }

            items[i] = SecsItem.L(SecsItem.A(objectType), SecsItem.L(names));
        }

        return SecsItem.L(SecsItem.L(items), EncodeStatus(errors));
    }

    public static SecsItem EncodeS14F10(
        string objectSpecifier,
        IReadOnlyList<KeyValuePair<string, SecsItem>> attributes,
        IReadOnlyList<Gem300Error> errors)
        => SecsItem.L(SecsItem.A(objectSpecifier), EncodePairs(attributes), EncodeStatus(errors));

    public static SecsItem EncodeActionOrDeleteReply(
        IReadOnlyList<KeyValuePair<string, SecsItem>> attributes,
        IReadOnlyList<Gem300Error> errors)
        => SecsItem.L(EncodePairs(attributes), EncodeStatus(errors));

    private static SecsItem EncodeStatus(IReadOnlyList<Gem300Error> errors)
        => SecsItem.L(SecsItem.U1(errors.Count == 0 ? (byte)0 : (byte)1), SecsItemReader.EncodeErrors(errors));

    private static SecsItem EncodePairs(IReadOnlyList<KeyValuePair<string, SecsItem>> pairs)
    {
        if (pairs.Count == 0)
        {
            return SecsItem.L();
        }

        var items = new SecsItem[pairs.Count];
        for (int i = 0; i < pairs.Count; i++)
        {
            items[i] = SecsItem.L(SecsItem.A(pairs[i].Key), pairs[i].Value);
        }

        return SecsItem.L(items);
    }

    private static Dictionary<string, SecsItem> ToDictionary(List<KeyValuePair<string, SecsItem>> pairs)
    {
        var dict = new Dictionary<string, SecsItem>(pairs.Count, StringComparer.Ordinal);
        for (int i = 0; i < pairs.Count; i++)
        {
            dict[pairs[i].Key] = pairs[i].Value;
        }

        return dict;
    }
}
