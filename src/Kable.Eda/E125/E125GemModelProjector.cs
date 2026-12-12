namespace Kable.Eda.E125;

using System;
using System.Collections.Generic;
using Kable.Gem;
using Kable.Gem.Modeling;
using Kable.Gem.Models;
using Kable.Hsms.Secs2;

/// <summary>
/// Projects declarative <see cref="GemModelDocument"/> or live <see cref="IGemEngine"/> registries into a SEMI E125 model.
/// </summary>
public static class E125GemModelProjector
{
    public static E125EquipmentModel Project(GemModelDocument document, string? equipmentId = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        string resolvedModel = string.IsNullOrWhiteSpace(document.ModelName) ? "Kable.Gem" : document.ModelName;
        string resolvedRev = string.IsNullOrWhiteSpace(document.SoftwareRevision) ? "1.0.0" : document.SoftwareRevision;
        string resolvedEqId = E125ProjectionHelpers.ResolveEquipmentId(equipmentId, document.DeviceId ?? 0, resolvedModel);

        List<E125ParameterDefinition> parameters = [];
        E125ProjectionHelpers.AppendVariables(parameters, document.Svids, E125ParameterKind.StatusVariable);
        E125ProjectionHelpers.AppendVariables(parameters, document.Dvids, E125ParameterKind.DataVariable);
        for (int i = 0; i < document.Ecids.Count; i++)
        {
            GemModelEcid ec = document.Ecids[i];
            parameters.Add(new E125ParameterDefinition(
                ec.Id.ToString(),
                ec.Name,
                ec.Format.ToString(),
                E125ParameterKind.EquipmentConstant,
                ec.Units,
                E125ProjectionHelpers.FormatSecsItem(ec.DefaultValue),
                E125ProjectionHelpers.FormatSecsItem(ec.MinValue),
                E125ProjectionHelpers.FormatSecsItem(ec.MaxValue)));
        }

        Dictionary<GemId, IReadOnlyList<GemId>> reportsById = new(document.Reports.Count);
        for (int i = 0; i < document.Reports.Count; i++)
        {
            reportsById[document.Reports[i].Rptid] = document.Reports[i].VariableIds;
        }

        Dictionary<GemId, IReadOnlyList<GemId>> linksByCeid = new(document.EventLinks.Count);
        for (int i = 0; i < document.EventLinks.Count; i++)
        {
            linksByCeid[document.EventLinks[i].Ceid] = document.EventLinks[i].ReportIds;
        }

        List<E125EventDefinition> events = new(document.Ceids.Count);
        for (int i = 0; i < document.Ceids.Count; i++)
        {
            GemModelEvent ev = document.Ceids[i];
            List<string> paramIds = [];
            if (linksByCeid.TryGetValue(ev.Ceid, out IReadOnlyList<GemId>? rptIds))
            {
                E125ProjectionHelpers.CollectReportParameterIds(
                    rptIds,
                    id => reportsById.TryGetValue(id, out IReadOnlyList<GemId>? vids) ? vids : [],
                    paramIds);
            }

            events.Add(new E125EventDefinition(ev.Ceid.ToString(), ev.Name, paramIds, ev.EnabledByDefault));
        }

        List<E125ExceptionDefinition> exceptions = new(document.Alarms.Count);
        for (int i = 0; i < document.Alarms.Count; i++)
        {
            GemModelAlarm al = document.Alarms[i];
            exceptions.Add(new E125ExceptionDefinition(
                al.Id.ToString(),
                al.Text,
                al.Code,
                al.Text,
                al.SetEventId?.ToString(),
                al.ClearEventId?.ToString()));
        }

        List<E125ModuleNode> children = E125ProjectionHelpers.BuildGem300Children(document.Gem300);
        Dictionary<string, string> rootAttrs = new(StringComparer.Ordinal);
        if (document.Profile.HasValue)
        {
            rootAttrs["GemProfile"] = document.Profile.Value.ToString();
        }

        Dictionary<string, string> metadata = E125ProjectionHelpers.BuildMetadata(document.Roles, document.DeviceId ?? 0);
        var rootNode = new E125ModuleNode(resolvedEqId, resolvedModel, "Equipment", parameters, events, exceptions, children, rootAttrs);
        return new E125EquipmentModel(resolvedEqId, resolvedModel, resolvedRev, rootNode, Metadata: metadata);
    }

    public static E125EquipmentModel Project(
        IGemEngine engine,
        GemModelDocument? supplementaryDocument = null,
        string? equipmentId = null)
    {
        ArgumentNullException.ThrowIfNull(engine);
        string resolvedEqId = E125ProjectionHelpers.ResolveEquipmentId(equipmentId, engine.Options.DeviceId, engine.Options.ModelName);

        IReadOnlyList<GemVariableDefinition> vars = engine.Variables.GetDefinitions();
        List<E125ParameterDefinition> parameters = new(vars.Count);
        for (int i = 0; i < vars.Count; i++)
        {
            GemVariableDefinition v = vars[i];
            parameters.Add(new E125ParameterDefinition(
                v.Id.ToString(),
                v.Name,
                v.Format.ToString(),
                E125ProjectionHelpers.MapKind(v.Kind),
                v.Units,
                E125ProjectionHelpers.FormatSecsItem(v.DefaultValue),
                E125ProjectionHelpers.FormatSecsItem(v.MinValue),
                E125ProjectionHelpers.FormatSecsItem(v.MaxValue)));
        }

        List<E125EventDefinition> events = ProjectLiveEvents(engine, supplementaryDocument);
        List<E125ExceptionDefinition> exceptions = ProjectLiveExceptions(engine, supplementaryDocument);
        List<E125ModuleNode> children = E125ProjectionHelpers.BuildGem300Children(supplementaryDocument?.Gem300);
        Dictionary<string, string> rootAttrs = new(StringComparer.Ordinal)
        {
            ["IdFormat"] = engine.Options.Dialect.IdFormat.ToString(),
            ["ClockFormat"] = engine.Options.Dialect.ClockFormat.ToString()
        };

        Dictionary<string, string> metadata = E125ProjectionHelpers.BuildMetadata(engine.Roles.Snapshot(), engine.Options.DeviceId);
        var rootNode = new E125ModuleNode(resolvedEqId, engine.Options.ModelName, "Equipment", parameters, events, exceptions, children, rootAttrs);
        return new E125EquipmentModel(resolvedEqId, engine.Options.ModelName, engine.Options.SoftwareRevision, rootNode, Metadata: metadata);
    }

    private static List<E125EventDefinition> ProjectLiveEvents(IGemEngine engine, GemModelDocument? supplementary)
    {
        HashSet<GemId> candidateIds = [.. engine.Events.GetEnabledEventIds()];
        foreach (GemId id in engine.Roles.Snapshot().Values)
        {
            candidateIds.Add(id);
        }

        if (supplementary is not null)
        {
            for (int i = 0; i < supplementary.Ceids.Count; i++)
            {
                candidateIds.Add(supplementary.Ceids[i].Ceid);
            }
        }

        List<GemId> sorted = [.. candidateIds];
        sorted.Sort();

        List<E125EventDefinition> events = [];
        for (int i = 0; i < sorted.Count; i++)
        {
            GemId ceid = sorted[i];
            if (!engine.Events.TryGetEvent(ceid, out GemEventDefinition? evDef) || evDef is null)
            {
                continue;
            }

            List<string> paramIds = [];
            IReadOnlyList<GemId> linkedRptIds = engine.Events.GetLinkedReportIds(ceid);
            E125ProjectionHelpers.CollectReportParameterIds(linkedRptIds, engine.Events.GetReportVariableIds, paramIds);
            events.Add(new E125EventDefinition(ceid.ToString(), evDef.Name, paramIds, engine.Events.IsEventEnabled(ceid)));
        }

        return events;
    }

    private static List<E125ExceptionDefinition> ProjectLiveExceptions(IGemEngine engine, GemModelDocument? supplementary)
    {
        Dictionary<GemId, GemModelAlarm> docAlarms = new();
        if (supplementary is not null)
        {
            for (int i = 0; i < supplementary.Alarms.Count; i++)
            {
                docAlarms[supplementary.Alarms[i].Id] = supplementary.Alarms[i];
            }
        }

        SecsItem s5f6 = engine.Alarms.HandleS5F5(null);
        List<E125ExceptionDefinition> exceptions = new(s5f6.Count);
        for (int i = 0; i < s5f6.Count; i++)
        {
            SecsItem entry = s5f6[i];
            if (entry.Format != SecsItemFormat.List || entry.Count != 3)
            {
                continue;
            }

            byte alcd = entry[0].GetBytes()[0];
            GemId alid = GemIdCodec.Decode(entry[1], "E125 ALID");
            string altx = entry[2].GetString();
            _ = docAlarms.TryGetValue(alid, out GemModelAlarm? meta);

            exceptions.Add(new E125ExceptionDefinition(
                alid.ToString(),
                altx,
                alcd & 0x7F,
                altx,
                meta?.SetEventId?.ToString(),
                meta?.ClearEventId?.ToString()));
        }

        return exceptions;
    }
}
