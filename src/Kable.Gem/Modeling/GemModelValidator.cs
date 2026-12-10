namespace Kable.Gem.Modeling;

using System;
using System.Collections.Generic;
using Kable.Gem.Dialects;
using Kable.Gem.Models;

using static GemModelBoundsValidator;
using static GemModelReferenceValidator;

/// <summary>
/// Validates <see cref="GemModelDocument"/> definitions, references, dialect compatibility, and ECID bounds.
/// </summary>
public static class GemModelValidator
{
    public static GemModelValidationResult Validate(GemModelDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        GemDialectOptions dialect = document.ResolveDialect();
        List<GemModelDiagnostic> diagnostics = [];

        HashSet<GemId> definedVids = [];
        HashSet<GemId> definedCeids = [];
        HashSet<GemId> definedRptids = [];

        ValidateVariables(document.Svids, "svids", dialect.IdFormat, definedVids, diagnostics);
        ValidateVariables(document.Dvids, "dvids", dialect.IdFormat, definedVids, diagnostics);
        ValidateEcids(document.Ecids, dialect.IdFormat, definedVids, diagnostics);
        ValidateEvents(document.Ceids, dialect.IdFormat, definedCeids, diagnostics);
        ValidateReports(document.Reports, dialect.IdFormat, definedVids, definedRptids, diagnostics);
        ValidateEventLinks(document.EventLinks, dialect.IdFormat, definedCeids, definedRptids, diagnostics);
        ValidateAlarms(document.Alarms, dialect.IdFormat, definedCeids, diagnostics);
        ValidateRemoteCommands(document.RemoteCommands, diagnostics);
        ValidateRoles(document.Roles, dialect.IdFormat, diagnostics);
        ValidateGem300(document.Gem300, diagnostics);

        return new GemModelValidationResult(diagnostics);
    }

    internal static void ValidateIdFormat(GemId id, GemIdFormat format, string path, List<GemModelDiagnostic> diagnostics)
    {
        switch (format)
        {
            case GemIdFormat.U2:
                if (!id.IsNumeric)
                {
                    diagnostics.Add(new GemModelDiagnostic(
                        "GEM_MODEL_ID_FORMAT",
                        $"ID '{id}' is non-numeric and incompatible with Dialect.IdFormat=U2.",
                        path));
                }
                else if (id.NumericValue > ushort.MaxValue)
                {
                    diagnostics.Add(new GemModelDiagnostic(
                        "GEM_MODEL_ID_OVERFLOW",
                        $"Numeric ID {id.NumericValue} exceeds U2 range (0..65535).",
                        path));
                }

                break;
            case GemIdFormat.U4:
                if (!id.IsNumeric)
                {
                    diagnostics.Add(new GemModelDiagnostic(
                        "GEM_MODEL_ID_FORMAT",
                        $"ID '{id}' is non-numeric and incompatible with Dialect.IdFormat=U4.",
                        path));
                }

                break;
            case GemIdFormat.Ascii:
                if (!id.IsNumeric && string.IsNullOrWhiteSpace(id.Text))
                {
                    diagnostics.Add(new GemModelDiagnostic("GEM_MODEL_ID_FORMAT", "ASCII ID cannot be empty.", path));
                }

                break;
        }
    }

    private static void ValidateVariables(
        IReadOnlyList<GemModelVariable> variables,
        string section,
        GemIdFormat idFormat,
        HashSet<GemId> definedVids,
        List<GemModelDiagnostic> diagnostics)
    {
        for (int i = 0; i < variables.Count; i++)
        {
            GemModelVariable item = variables[i];
            string path = $"{section}[{i}]";
            ValidateIdFormat(item.Id, idFormat, $"{path}.id", diagnostics);
            if (!definedVids.Add(item.Id))
            {
                diagnostics.Add(new GemModelDiagnostic(
                    "GEM_MODEL_DUPLICATE_VID",
                    $"Duplicate variable ID '{item.Id}'.",
                    $"{path}.id"));
            }

            if (string.IsNullOrWhiteSpace(item.Name))
            {
                diagnostics.Add(new GemModelDiagnostic(
                    "GEM_MODEL_EMPTY_NAME",
                    "Variable name cannot be empty.",
                    $"{path}.name"));
            }

            ValidateFormatMatch(item.DefaultValue, item.Format, "DefaultValue", $"{path}.default", diagnostics);
        }
    }

    private static void ValidateEcids(
        IReadOnlyList<GemModelEcid> ecids,
        GemIdFormat idFormat,
        HashSet<GemId> definedVids,
        List<GemModelDiagnostic> diagnostics)
    {
        for (int i = 0; i < ecids.Count; i++)
        {
            GemModelEcid item = ecids[i];
            string path = $"ecids[{i}]";
            ValidateIdFormat(item.Id, idFormat, $"{path}.id", diagnostics);
            if (!definedVids.Add(item.Id))
            {
                diagnostics.Add(new GemModelDiagnostic(
                    "GEM_MODEL_DUPLICATE_VID",
                    $"Duplicate variable/ECID ID '{item.Id}'.",
                    $"{path}.id"));
            }

            if (string.IsNullOrWhiteSpace(item.Name))
            {
                diagnostics.Add(new GemModelDiagnostic(
                    "GEM_MODEL_EMPTY_NAME",
                    "ECID name cannot be empty.",
                    $"{path}.name"));
            }

            ValidateEcidBounds(item, path, diagnostics);
        }
    }

    private static void ValidateEvents(
        IReadOnlyList<GemModelEvent> events,
        GemIdFormat idFormat,
        HashSet<GemId> definedCeids,
        List<GemModelDiagnostic> diagnostics)
    {
        for (int i = 0; i < events.Count; i++)
        {
            GemModelEvent ev = events[i];
            string path = $"ceids[{i}]";
            ValidateIdFormat(ev.Ceid, idFormat, $"{path}.ceid", diagnostics);
            if (!definedCeids.Add(ev.Ceid))
            {
                diagnostics.Add(new GemModelDiagnostic(
                    "GEM_MODEL_DUPLICATE_CEID",
                    $"Duplicate CEID '{ev.Ceid}'.",
                    $"{path}.ceid"));
            }

            if (string.IsNullOrWhiteSpace(ev.Name))
            {
                diagnostics.Add(new GemModelDiagnostic(
                    "GEM_MODEL_EMPTY_NAME",
                    "Collection event name cannot be empty.",
                    $"{path}.name"));
            }
        }
    }

    private static void ValidateRemoteCommands(
        IReadOnlyList<GemModelRemoteCommand> commands,
        List<GemModelDiagnostic> diagnostics)
    {
        HashSet<string> seen = new(StringComparer.Ordinal);
        for (int i = 0; i < commands.Count; i++)
        {
            GemModelRemoteCommand cmd = commands[i];
            string path = $"remoteCommands[{i}]";
            if (string.IsNullOrWhiteSpace(cmd.Name))
            {
                diagnostics.Add(new GemModelDiagnostic(
                    "GEM_MODEL_EMPTY_NAME",
                    "Remote command name cannot be empty.",
                    $"{path}.name"));
            }
            else if (!seen.Add(cmd.Name))
            {
                diagnostics.Add(new GemModelDiagnostic(
                    "GEM_MODEL_DUPLICATE_COMMAND",
                    $"Duplicate remote command '{cmd.Name}'.",
                    $"{path}.name"));
            }
        }
    }

    private static void ValidateRoles(
        IReadOnlyDictionary<string, GemId> roles,
        GemIdFormat idFormat,
        List<GemModelDiagnostic> diagnostics)
    {
        HashSet<GemId> seenIds = [];
        foreach (KeyValuePair<string, GemId> kvp in roles)
        {
            if (string.IsNullOrWhiteSpace(kvp.Key))
            {
                diagnostics.Add(new GemModelDiagnostic(
                    "GEM_MODEL_INVALID_ROLE",
                    "Semantic role key cannot be empty.",
                    "roles"));
                continue;
            }

            string path = $"roles[{kvp.Key}]";
            ValidateIdFormat(kvp.Value, idFormat, path, diagnostics);
            if (!seenIds.Add(kvp.Value))
            {
                diagnostics.Add(new GemModelDiagnostic(
                    "GEM_MODEL_DUPLICATE_ROLE_ID",
                    $"Multiple semantic roles map to the same ID '{kvp.Value}'.",
                    path));
            }
        }
    }
}
