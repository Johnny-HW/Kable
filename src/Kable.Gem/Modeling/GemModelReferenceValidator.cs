namespace Kable.Gem.Modeling;

using System;
using System.Collections.Generic;
using Kable.Gem.Dialects;
using Kable.Gem.Models;

internal static class GemModelReferenceValidator
{
    public static void ValidateReports(
        IReadOnlyList<GemModelReport> reports,
        GemIdFormat idFormat,
        HashSet<GemId> definedVids,
        HashSet<GemId> definedRptids,
        List<GemModelDiagnostic> diagnostics)
    {
        for (int i = 0; i < reports.Count; i++)
        {
            GemModelReport report = reports[i];
            string path = $"reports[{i}]";
            GemModelValidator.ValidateIdFormat(report.Rptid, idFormat, $"{path}.rptid", diagnostics);
            if (!definedRptids.Add(report.Rptid))
            {
                diagnostics.Add(new GemModelDiagnostic(
                    "GEM_MODEL_DUPLICATE_RPTID",
                    $"Duplicate RPTID '{report.Rptid}'.",
                    $"{path}.rptid"));
            }

            for (int v = 0; v < report.VariableIds.Count; v++)
            {
                GemId vid = report.VariableIds[v];
                string vidPath = $"{path}.vids[{v}]";
                GemModelValidator.ValidateIdFormat(vid, idFormat, vidPath, diagnostics);
                if (!definedVids.Contains(vid))
                {
                    diagnostics.Add(new GemModelDiagnostic(
                        "GEM_MODEL_UNRESOLVED_VID",
                        $"Report '{report.Rptid}' references undefined VID '{vid}'.",
                        vidPath));
                }
            }
        }
    }

    public static void ValidateEventLinks(
        IReadOnlyList<GemModelEventLink> links,
        GemIdFormat idFormat,
        HashSet<GemId> definedCeids,
        HashSet<GemId> definedRptids,
        List<GemModelDiagnostic> diagnostics)
    {
        HashSet<GemId> seenLinkCeids = [];
        for (int i = 0; i < links.Count; i++)
        {
            GemModelEventLink link = links[i];
            string path = $"eventLinks[{i}]";
            GemModelValidator.ValidateIdFormat(link.Ceid, idFormat, $"{path}.ceid", diagnostics);
            if (!seenLinkCeids.Add(link.Ceid))
            {
                diagnostics.Add(new GemModelDiagnostic(
                    "GEM_MODEL_DUPLICATE_EVENT_LINK",
                    $"Duplicate eventLink for CEID '{link.Ceid}'.",
                    $"{path}.ceid"));
            }

            if (!definedCeids.Contains(link.Ceid))
            {
                diagnostics.Add(new GemModelDiagnostic(
                    "GEM_MODEL_UNRESOLVED_CEID",
                    $"EventLink references undefined CEID '{link.Ceid}'.",
                    $"{path}.ceid"));
            }

            for (int r = 0; r < link.ReportIds.Count; r++)
            {
                GemId rptid = link.ReportIds[r];
                string rptPath = $"{path}.rptids[{r}]";
                GemModelValidator.ValidateIdFormat(rptid, idFormat, rptPath, diagnostics);
                if (!definedRptids.Contains(rptid))
                {
                    diagnostics.Add(new GemModelDiagnostic(
                        "GEM_MODEL_UNRESOLVED_RPTID",
                        $"EventLink '{link.Ceid}' references undefined RPTID '{rptid}'.",
                        rptPath));
                }
            }
        }
    }

    public static void ValidateAlarms(
        IReadOnlyList<GemModelAlarm> alarms,
        GemIdFormat idFormat,
        HashSet<GemId> definedCeids,
        List<GemModelDiagnostic> diagnostics)
    {
        HashSet<GemId> seenAlids = [];
        for (int i = 0; i < alarms.Count; i++)
        {
            GemModelAlarm alarm = alarms[i];
            string path = $"alarms[{i}]";
            GemModelValidator.ValidateIdFormat(alarm.Id, idFormat, $"{path}.id", diagnostics);
            if (!seenAlids.Add(alarm.Id))
            {
                diagnostics.Add(new GemModelDiagnostic(
                    "GEM_MODEL_DUPLICATE_ALID",
                    $"Duplicate ALID '{alarm.Id}'.",
                    $"{path}.id"));
            }

            if (string.IsNullOrWhiteSpace(alarm.Text))
            {
                diagnostics.Add(new GemModelDiagnostic(
                    "GEM_MODEL_EMPTY_NAME",
                    "Alarm text cannot be empty.",
                    $"{path}.text"));
            }

            ValidateAlarmEventRef(alarm.Id, alarm.SetEventId, "setEventId", idFormat, definedCeids, path, diagnostics);
            ValidateAlarmEventRef(alarm.Id, alarm.ClearEventId, "clearEventId", idFormat, definedCeids, path, diagnostics);
        }
    }

    private static void ValidateAlarmEventRef(
        GemId alarmId,
        GemId? eventId,
        string fieldName,
        GemIdFormat idFormat,
        HashSet<GemId> definedCeids,
        string alarmPath,
        List<GemModelDiagnostic> diagnostics)
    {
        if (!eventId.HasValue)
        {
            return;
        }

        string refPath = $"{alarmPath}.{fieldName}";
        GemModelValidator.ValidateIdFormat(eventId.Value, idFormat, refPath, diagnostics);
        if (!definedCeids.Contains(eventId.Value))
        {
            diagnostics.Add(new GemModelDiagnostic(
                "GEM_MODEL_UNRESOLVED_CEID",
                $"Alarm '{alarmId}' {fieldName} references undefined CEID '{eventId.Value}'.",
                refPath));
        }
    }
}
