namespace Kable.Gem300.Host;

using System;
using System.Collections.Generic;
using Kable.Gem300.Abstractions;
using Kable.Gem300.E40;
using Kable.Gem300.E87;
using Kable.Hsms.Secs2;

/// <summary>
/// Shared SECS-II reply decoders for <see cref="Gem300HostSimulator"/>.
/// </summary>
internal static class Gem300HostReplyDecoder
{
    public static E87ActionResult DecodeE87Ack(SecsItem? body, string context)
    {
        SecsItem root = SecsItemReader.ReadList(body, context, exactCount: 2);
        var caack = (E87Caack)SecsItemReader.ReadByte(root[0], $"{context}.CAACK");
        return new E87ActionResult(caack, DecodeErrors(root[1], $"{context}.Errors"));
    }

    public static Gem300HostAttributeQueryResult DecodeAttributeQueryReply(SecsItem? body, string context)
    {
        SecsItem root = SecsItemReader.ReadList(body, context, exactCount: 2);
        SecsItem objList = SecsItemReader.ReadList(root[0], $"{context}.Objects");
        var objects = new Gem300HostObjectAttributes[objList.Count];
        for (int i = 0; i < objList.Count; i++)
        {
            SecsItem entry = SecsItemReader.ReadList(objList[i], $"{context}.Objects[{i}]", exactCount: 2);
            string objId = SecsItemReader.ReadAscii(entry[0], $"{context}.Objects[{i}].OBJID");
            objects[i] = new Gem300HostObjectAttributes(objId, DecodePairsDictionary(entry[1], $"{context}.Objects[{i}].Attrs"));
        }

        return new Gem300HostAttributeQueryResult(objects, DecodeE39Status(root[1], $"{context}.Status"));
    }

    public static Gem300HostObjectTypesResult DecodeObjectTypesReply(SecsItem? body, string context)
    {
        SecsItem root = SecsItemReader.ReadList(body, context, exactCount: 2);
        List<string> types = SecsItemReader.ReadAsciiList(root[0], $"{context}.ObjectTypes");
        return new Gem300HostObjectTypesResult(types, DecodeE39Status(root[1], $"{context}.Status"));
    }

    public static Gem300HostAttributeNamesResult DecodeAttributeNamesReply(SecsItem? body, string context)
    {
        SecsItem root = SecsItemReader.ReadList(body, context, exactCount: 2);
        SecsItem list = SecsItemReader.ReadList(root[0], $"{context}.Types");
        var entries = new Gem300HostTypeAttributes[list.Count];
        for (int i = 0; i < list.Count; i++)
        {
            SecsItem entry = SecsItemReader.ReadList(list[i], $"{context}.Types[{i}]", exactCount: 2);
            string typeName = SecsItemReader.ReadAscii(entry[0], $"{context}.Types[{i}].OBJTYPE");
            List<string> attrNames = SecsItemReader.ReadAsciiList(entry[1], $"{context}.Types[{i}].ATTRIDs");
            entries[i] = new Gem300HostTypeAttributes(typeName, attrNames);
        }

        return new Gem300HostAttributeNamesResult(entries, DecodeE39Status(root[1], $"{context}.Status"));
    }

    public static Gem300HostCreateObjectResult DecodeCreateObjectReply(SecsItem? body, string context)
    {
        SecsItem root = SecsItemReader.ReadList(body, context, exactCount: 3);
        string objSpec = SecsItemReader.ReadAscii(root[0], $"{context}.OBJSPEC");
        IReadOnlyDictionary<string, SecsItem> attrs = DecodePairsDictionary(root[1], $"{context}.Attrs");
        return new Gem300HostCreateObjectResult(objSpec, attrs, DecodeE39Status(root[2], $"{context}.Status"));
    }

    public static Gem300HostActionResult DecodeActionOrDeleteReply(SecsItem? body, string context)
    {
        SecsItem root = SecsItemReader.ReadList(body, context, exactCount: 2);
        IReadOnlyDictionary<string, SecsItem> results = DecodePairsDictionary(root[0], $"{context}.Results");
        return new Gem300HostActionResult(results, DecodeE39Status(root[1], $"{context}.Status"));
    }

    public static Gem300HostJobAckResult DecodeJobAck(SecsItem? body, string context)
    {
        SecsItem root = SecsItemReader.ReadList(body, context, exactCount: 2);
        string jobId = SecsItemReader.ReadAscii(root[0], $"{context}.JobId");
        (bool accepted, IReadOnlyList<Gem300Error> errors) = DecodeAckBlock(root[1], $"{context}.Ack");
        return new Gem300HostJobAckResult(jobId, accepted, errors);
    }

    public static Gem300HostMultiJobAckResult DecodeMultiJobAck(SecsItem? body, string context)
    {
        SecsItem root = SecsItemReader.ReadList(body, context, exactCount: 2);
        List<string> jobIds = SecsItemReader.ReadAsciiList(root[0], $"{context}.JobIds");
        (bool accepted, IReadOnlyList<Gem300Error> errors) = DecodeAckBlock(root[1], $"{context}.Ack");
        return new Gem300HostMultiJobAckResult(jobIds, accepted, errors);
    }

    public static IReadOnlyList<Gem300HostProcessJobSummary> DecodeProcessJobSummaries(SecsItem? body, string context)
    {
        SecsItem list = SecsItemReader.ReadList(body, context);
        var summaries = new Gem300HostProcessJobSummary[list.Count];
        for (int i = 0; i < list.Count; i++)
        {
            SecsItem entry = SecsItemReader.ReadList(list[i], $"{context}[{i}]", exactCount: 2);
            string id = SecsItemReader.ReadAscii(entry[0], $"{context}[{i}].PRJOBID");
            var state = (E40ProcessJobState)SecsItemReader.ReadByte(entry[1], $"{context}[{i}].PRSTATE");
            summaries[i] = new Gem300HostProcessJobSummary(id, state);
        }

        return summaries;
    }

    public static uint DecodeRemainingSpace(SecsItem? body, string context)
    {
        if (body is null)
        {
            throw new FormatException($"{context} is missing body.");
        }

        return SecsItemReader.ReadUInt32(body, context);
    }

    private static (bool Accepted, IReadOnlyList<Gem300Error> Errors) DecodeAckBlock(SecsItem item, string context)
    {
        SecsItem ack = SecsItemReader.ReadList(item, context, exactCount: 2);
        bool accepted = E40SecsFieldParser.ParseBoolean(ack[0], $"{context}.ACKA");
        return (accepted, DecodeErrors(ack[1], $"{context}.Errors"));
    }

    private static Gem300E39Status DecodeE39Status(SecsItem item, string context)
    {
        SecsItem status = SecsItemReader.ReadList(item, context, exactCount: 2);
        byte objAck = SecsItemReader.ReadByte(status[0], $"{context}.OBJACK");
        return new Gem300E39Status(objAck, DecodeErrors(status[1], $"{context}.Errors"));
    }

    private static IReadOnlyList<Gem300Error> DecodeErrors(SecsItem item, string context)
    {
        SecsItem list = SecsItemReader.ReadList(item, context);
        var errors = new Gem300Error[list.Count];
        for (int i = 0; i < list.Count; i++)
        {
            SecsItem entry = SecsItemReader.ReadList(list[i], $"{context}[{i}]", exactCount: 2);
            uint code = SecsItemReader.ReadUInt32(entry[0], $"{context}[{i}].ERRCODE");
            string text = SecsItemReader.ReadAscii(entry[1], $"{context}[{i}].ERRTEXT");
            errors[i] = new Gem300Error(code, text);
        }

        return errors;
    }

    private static IReadOnlyDictionary<string, SecsItem> DecodePairsDictionary(SecsItem item, string context)
    {
        List<KeyValuePair<string, SecsItem>> pairs = SecsItemReader.ReadNameValuePairs(item, context);
        var dict = new Dictionary<string, SecsItem>(pairs.Count, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < pairs.Count; i++)
        {
            dict[pairs[i].Key] = pairs[i].Value;
        }

        return dict;
    }
}
