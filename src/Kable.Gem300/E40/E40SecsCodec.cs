namespace Kable.Gem300.E40;

using System;
using System.Collections.Generic;
using Kable.Gem300.Abstractions;
using Kable.Hsms.Secs2;

/// <summary>
/// Encodes and decodes SEMI E40 Stream 16 SECS-II request and reply payloads.
/// </summary>
internal static class E40SecsCodec
{
    public static E40ProcessJobCommandRequest DecodeS16F5(SecsItem? body)
    {
        SecsItem root = SecsItemReader.ReadList(body, "S16F5", minCount: 3);
        uint dataId = 0;
        int offset = 0;
        if (root.Count == 4)
        {
            dataId = SecsItemReader.ReadUInt32(root[0], "S16F5 DATAID");
            offset = 1;
        }
        else if (root.Count == 3 && SecsItemReader.TryReadUInt32(root[0], out uint parsedId))
        {
            dataId = parsedId;
            offset = 1;
        }
        else if (root.Count > 4)
        {
            throw new FormatException($"S16F5 expected 3 or 4 items, received {root.Count}.");
        }

        string jobId = SecsItemReader.ReadAscii(root[offset], "S16F5 PRJOBID", allowEmpty: false);
        E40ProcessJobCommand cmd = E40SecsFieldParser.ParseProcessJobCommand(root[offset + 1], "S16F5 PRCMD");
        IReadOnlyDictionary<string, SecsItem> parameters = offset + 2 < root.Count
            ? E40SecsFieldParser.ToDictionary(SecsItemReader.ReadNameValuePairs(root[offset + 2], "S16F5 Params"))
            : new Dictionary<string, SecsItem>(StringComparer.OrdinalIgnoreCase);

        return new E40ProcessJobCommandRequest(dataId, jobId, cmd, parameters);
    }

    public static E40ProcessJobCreateRequest DecodeS16F11(SecsItem? body)
    {
        SecsItem root = SecsItemReader.ReadList(body, "S16F11", minCount: 6);
        uint dataId = SecsItemReader.ReadUInt32(root[0], "S16F11 DATAID");
        return DecodeJobDefinition(root, dataId, startIndex: 1, "S16F11");
    }

    public static (uint DataId, IReadOnlyList<E40ProcessJobCreateRequest> Jobs) DecodeS16F15(SecsItem? body)
    {
        SecsItem root = SecsItemReader.ReadList(body, "S16F15", exactCount: 2);
        uint dataId = SecsItemReader.ReadUInt32(root[0], "S16F15 DATAID");
        SecsItem jobList = SecsItemReader.ReadList(root[1], "S16F15 Jobs");

        var jobs = new List<E40ProcessJobCreateRequest>(jobList.Count);
        for (int i = 0; i < jobList.Count; i++)
        {
            SecsItem jobItem = SecsItemReader.ReadList(jobList[i], $"S16F15.Job[{i}]", minCount: 5);
            jobs.Add(DecodeJobDefinition(jobItem, dataId, startIndex: 0, $"S16F15.Job[{i}]"));
        }

        return (dataId, jobs);
    }

    public static IReadOnlyList<string> DecodeS16F17(SecsItem? body)
    {
        if (body is not null && body.Format is SecsItemFormat.Ascii or SecsItemFormat.Jis8)
        {
            string single = SecsItemReader.ReadAscii(body, "S16F17 PRJOBID", allowEmpty: false);
            return [single];
        }

        SecsItem list = SecsItemReader.ReadList(body, "S16F17");
        if (list.Count == 2 && SecsItemReader.TryReadUInt32(list[0], out _) && list[1].Format == SecsItemFormat.List)
        {
            return SecsItemReader.ReadAsciiList(list[1], "S16F17 PRJOBIDs", allowEmptyElement: false);
        }

        return SecsItemReader.ReadAsciiList(list, "S16F17 PRJOBIDs", allowEmptyElement: false);
    }

    public static E40ControlCommandRequest DecodeS16F27(SecsItem? body)
    {
        SecsItem root = SecsItemReader.ReadList(body, "S16F27", minCount: 3);
        uint dataId = 0;
        int offset = 0;
        if (root.Count == 4)
        {
            dataId = SecsItemReader.ReadUInt32(root[0], "S16F27 DATAID");
            offset = 1;
        }
        else if (root.Count > 4)
        {
            throw new FormatException($"S16F27 expected 3 or 4 items, received {root.Count}.");
        }

        string jobId = SecsItemReader.ReadAscii(root[offset], "S16F27 CTLJOBID", allowEmpty: false);
        string command = E40SecsFieldParser.ParseControlCommandName(root[offset + 1], "S16F27 CTLJOBCMD");
        Dictionary<string, SecsItem> parameters = E40SecsFieldParser.ToDictionary(
            SecsItemReader.ReadNameValuePairs(root[offset + 2], "S16F27 Params"));

        return new E40ControlCommandRequest(dataId, jobId, command, parameters);
    }

    public static SecsItem EncodeJobAck(string jobId, E40ActionResult result)
        => SecsItem.L(
            SecsItem.A(jobId),
            SecsItem.L(SecsItem.Bool(result.Succeeded), SecsItemReader.EncodeErrors(result.Errors)));

    public static SecsItem EncodeMultiJobAck(IReadOnlyList<string> jobIds, E40ActionResult result)
    {
        var ids = new SecsItem[jobIds.Count];
        for (int i = 0; i < jobIds.Count; i++)
        {
            ids[i] = SecsItem.A(jobIds[i]);
        }

        return SecsItem.L(
            SecsItem.L(ids),
            SecsItem.L(SecsItem.Bool(result.Succeeded), SecsItemReader.EncodeErrors(result.Errors)));
    }

    public static SecsItem EncodeS16F20(IReadOnlyList<E40ProcessJob> jobs)
    {
        var items = new SecsItem[jobs.Count];
        for (int i = 0; i < jobs.Count; i++)
        {
            items[i] = SecsItem.L(SecsItem.A(jobs[i].ProcessJobId), SecsItem.U1((byte)jobs[i].State));
        }

        return SecsItem.L(items);
    }

    public static SecsItem EncodeS16F22(uint remainingSpace) => SecsItem.U4(remainingSpace);

    public static SecsItem EncodeMaterialList(IReadOnlyList<E40MaterialSpec> materials)
    {
        var items = new SecsItem[materials.Count];
        for (int i = 0; i < materials.Count; i++)
        {
            E40MaterialSpec mat = materials[i];
            if (!string.IsNullOrEmpty(mat.SubstrateId))
            {
                items[i] = SecsItem.A(mat.SubstrateId);
                continue;
            }

            var slotItems = new SecsItem[mat.Slots.Count];
            for (int j = 0; j < mat.Slots.Count; j++)
            {
                slotItems[j] = SecsItem.U1(mat.Slots[j]);
            }

            items[i] = SecsItem.L(SecsItem.A(mat.CarrierId), SecsItem.L(slotItems));
        }

        return SecsItem.L(items);
    }

    private static E40ProcessJobCreateRequest DecodeJobDefinition(
        SecsItem root,
        uint dataId,
        int startIndex,
        string context)
    {
        string jobId = SecsItemReader.ReadAscii(root[startIndex], $"{context}.PRJOBID", allowEmpty: false);
        E40MaterialFormat mf = E40SecsFieldParser.ParseMaterialFormat(root[startIndex + 1], $"{context}.MF");
        List<E40MaterialSpec> materials = E40SecsFieldParser.ParseMaterialList(root[startIndex + 2], mf, $"{context}.PRMtlNameList");
        E40RecipeSpec recipe = E40SecsFieldParser.ParseRecipeSpec(root[startIndex + 3], $"{context}.RecipeSpec");
        bool processStart = E40SecsFieldParser.ParseBoolean(root[startIndex + 4], $"{context}.PRProcessStart");

        List<string> pauseEvents = startIndex + 5 < root.Count
            ? SecsItemReader.ReadAsciiList(root[startIndex + 5], $"{context}.PRPauseEvent", allowEmptyElement: false)
            : [];

        return new E40ProcessJobCreateRequest(dataId, jobId, mf, materials, recipe, processStart, pauseEvents);
    }
}
