namespace Kable.Gem.Modeling;

using System;
using System.Collections.Generic;
using Kable.Hsms.Secs2;

internal static class GemModelBoundsValidator
{
    public static void ValidateEcidBounds(GemModelEcid item, string path, List<GemModelDiagnostic> diagnostics)
    {
        ValidateFormatMatch(item.DefaultValue, item.Format, "DefaultValue", $"{path}.default", diagnostics);
        ValidateFormatMatch(item.MinValue, item.Format, "MinValue", $"{path}.min", diagnostics);
        ValidateFormatMatch(item.MaxValue, item.Format, "MaxValue", $"{path}.max", diagnostics);

        if (item.MinValue is null && item.MaxValue is null)
        {
            return;
        }

        if (!IsNumericFormat(item.Format))
        {
            diagnostics.Add(new GemModelDiagnostic(
                "GEM_MODEL_INVALID_ECID_BOUNDS",
                $"ECID '{item.Id}' specifies min/max bounds on non-numeric format {item.Format}.",
                path));
            return;
        }

        if (item.MinValue != null && item.MaxValue != null &&
            item.MinValue.Format == item.Format && item.MaxValue.Format == item.Format &&
            CompareNumeric(item.MinValue, item.MaxValue) > 0)
        {
            diagnostics.Add(new GemModelDiagnostic(
                "GEM_MODEL_INVALID_ECID_BOUNDS",
                $"ECID '{item.Id}' has MinValue greater than MaxValue.",
                path));
        }

        if (item.DefaultValue is null || item.DefaultValue.Format != item.Format)
        {
            return;
        }

        if (item.MinValue != null && item.MinValue.Format == item.Format &&
            CompareNumeric(item.DefaultValue, item.MinValue) < 0)
        {
            diagnostics.Add(new GemModelDiagnostic(
                "GEM_MODEL_INVALID_ECID_BOUNDS",
                $"ECID '{item.Id}' DefaultValue is less than MinValue.",
                $"{path}.default"));
        }

        if (item.MaxValue != null && item.MaxValue.Format == item.Format &&
            CompareNumeric(item.DefaultValue, item.MaxValue) > 0)
        {
            diagnostics.Add(new GemModelDiagnostic(
                "GEM_MODEL_INVALID_ECID_BOUNDS",
                $"ECID '{item.Id}' DefaultValue is greater than MaxValue.",
                $"{path}.default"));
        }
    }

    public static void ValidateFormatMatch(
        SecsItem? value,
        SecsItemFormat expectedFormat,
        string fieldName,
        string path,
        List<GemModelDiagnostic> diagnostics)
    {
        if (value != null && value.Format != expectedFormat)
        {
            diagnostics.Add(new GemModelDiagnostic(
                "GEM_MODEL_VALUE_FORMAT_MISMATCH",
                $"{fieldName} format {value.Format} does not match declared format {expectedFormat}.",
                path));
        }
    }

    public static void ValidateGem300(Gem300ModelMetadata? gem300, List<GemModelDiagnostic> diagnostics)
    {
        if (gem300 is null) { return; }

        HashSet<string> objTypes = new(StringComparer.Ordinal);
        for (int i = 0; i < gem300.ObjectTypes.Count; i++)
        {
            string name = gem300.ObjectTypes[i].TypeName;
            if (!objTypes.Add(name))
            {
                diagnostics.Add(new GemModelDiagnostic("GEM_MODEL_DUPLICATE_GEM300_ID", $"Duplicate GEM300 object type '{name}'.", $"gem300.objectTypes[{i}]"));
            }
        }

        HashSet<string> loadPorts = new(StringComparer.Ordinal);
        for (int i = 0; i < gem300.LoadPorts.Count; i++)
        {
            string portId = gem300.LoadPorts[i].PortId;
            if (!loadPorts.Add(portId))
            {
                diagnostics.Add(new GemModelDiagnostic("GEM_MODEL_DUPLICATE_GEM300_ID", $"Duplicate GEM300 load port '{portId}'.", $"gem300.loadPorts[{i}]"));
            }
        }

        HashSet<string> modules = new(StringComparer.Ordinal);
        for (int i = 0; i < gem300.ProcessModules.Count; i++)
        {
            string modId = gem300.ProcessModules[i].ModuleId;
            if (!modules.Add(modId))
            {
                diagnostics.Add(new GemModelDiagnostic(
                    "GEM_MODEL_DUPLICATE_GEM300_ID",
                    $"Duplicate GEM300 process module '{modId}'.",
                    $"gem300.processModules[{i}]"));
            }
        }
    }

    private static bool IsNumericFormat(SecsItemFormat format)
        => format is SecsItemFormat.I1 or SecsItemFormat.I2 or SecsItemFormat.I4 or SecsItemFormat.I8
            or SecsItemFormat.U1 or SecsItemFormat.U2 or SecsItemFormat.U4 or SecsItemFormat.U8
            or SecsItemFormat.F4 or SecsItemFormat.F8;

    private static int CompareNumeric(SecsItem left, SecsItem right) => left.Format switch
    {
        SecsItemFormat.I1 => left.GetI1().CompareTo(right.GetI1()),
        SecsItemFormat.I2 => left.GetI2().CompareTo(right.GetI2()),
        SecsItemFormat.I4 => left.GetI4().CompareTo(right.GetI4()),
        SecsItemFormat.I8 => left.GetI8().CompareTo(right.GetI8()),
        SecsItemFormat.U1 => left.GetU1().CompareTo(right.GetU1()),
        SecsItemFormat.U2 => left.GetU2().CompareTo(right.GetU2()),
        SecsItemFormat.U4 => left.GetU4().CompareTo(right.GetU4()),
        SecsItemFormat.U8 => left.GetU8().CompareTo(right.GetU8()),
        SecsItemFormat.F4 => left.GetF4().CompareTo(right.GetF4()),
        SecsItemFormat.F8 => left.GetF8().CompareTo(right.GetF8()),
        _ => 0
    };
}
