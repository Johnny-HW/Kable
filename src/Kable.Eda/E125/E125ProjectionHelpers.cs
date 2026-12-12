namespace Kable.Eda.E125;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Kable.Gem.Modeling;
using Kable.Gem.Models;
using Kable.Hsms.Secs2;

internal static class E125ProjectionHelpers
{
    public static void AppendVariables(List<E125ParameterDefinition> target, IReadOnlyList<GemModelVariable> source, E125ParameterKind kind)
    {
        for (int i = 0; i < source.Count; i++)
        {
            GemModelVariable v = source[i];
            target.Add(new E125ParameterDefinition(v.Id.ToString(), v.Name, v.Format.ToString(), kind, v.Units, FormatSecsItem(v.DefaultValue)));
        }
    }

    public static void CollectReportParameterIds(
        IReadOnlyList<GemId> reportIds,
        Func<GemId, IReadOnlyList<GemId>> getReportVars,
        List<string> target)
    {
        HashSet<string> seen = new(StringComparer.Ordinal);
        for (int r = 0; r < reportIds.Count; r++)
        {
            IReadOnlyList<GemId> vids = getReportVars(reportIds[r]);
            for (int v = 0; v < vids.Count; v++)
            {
                string vidStr = vids[v].ToString();
                if (seen.Add(vidStr))
                {
                    target.Add(vidStr);
                }
            }
        }
    }

    public static List<E125ModuleNode> BuildGem300Children(Gem300ModelMetadata? metadata)
    {
        List<E125ModuleNode> children = [];
        if (metadata is null)
        {
            return children;
        }

        for (int i = 0; i < metadata.LoadPorts.Count; i++)
        {
            Gem300LoadPortMetadata lp = metadata.LoadPorts[i];
            children.Add(new E125ModuleNode(
                lp.PortId,
                lp.PortId,
                "LoadPort",
                [],
                [],
                [],
                [],
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["PortNumber"] = lp.PortNumber.ToString(CultureInfo.InvariantCulture),
                    ["Capacity"] = lp.Capacity.ToString(CultureInfo.InvariantCulture),
                    ["AccessMode"] = lp.AccessMode
                }));
        }

        for (int i = 0; i < metadata.ProcessModules.Count; i++)
        {
            Gem300ProcessModuleMetadata pm = metadata.ProcessModules[i];
            string displayName = string.IsNullOrWhiteSpace(pm.Name) ? pm.ModuleId : pm.Name;
            children.Add(new E125ModuleNode(
                pm.ModuleId,
                displayName,
                "ProcessModule",
                [],
                [],
                [],
                [],
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["Capacity"] = pm.Capacity.ToString(CultureInfo.InvariantCulture)
                }));
        }

        return children;
    }

    public static Dictionary<string, string> BuildMetadata(IReadOnlyDictionary<string, GemId> roles, ushort deviceId)
        => new(StringComparer.Ordinal)
        {
            ["DeviceId"] = deviceId.ToString(CultureInfo.InvariantCulture),
            ["SemanticRoleCount"] = roles.Count.ToString(CultureInfo.InvariantCulture)
        };

    public static E125ParameterKind MapKind(GemVariableKind kind) => kind switch
    {
        GemVariableKind.Svid => E125ParameterKind.StatusVariable,
        GemVariableKind.Dvid => E125ParameterKind.DataVariable,
        GemVariableKind.Ecid => E125ParameterKind.EquipmentConstant,
        _ => E125ParameterKind.StatusVariable
    };

    public static string ResolveEquipmentId(string? explicitId, ushort deviceId, string modelName)
        => !string.IsNullOrWhiteSpace(explicitId)
            ? explicitId
            : deviceId > 0
                ? $"{modelName}-{deviceId.ToString(CultureInfo.InvariantCulture)}"
                : modelName;

    public static string? FormatSecsItem(SecsItem? item)
    {
        if (item is null)
        {
            return null;
        }

        if (item.Format is SecsItemFormat.Ascii or SecsItemFormat.Jis8)
        {
            return item.GetString();
        }

        if (item.Format == SecsItemFormat.List)
        {
            var sb = new StringBuilder("[");
            for (int i = 0; i < item.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append(", ");
                }

                sb.Append(FormatSecsItem(item[i]));
            }

            sb.Append(']');
            return sb.ToString();
        }

        if (item.Format == SecsItemFormat.Binary)
        {
            return Convert.ToHexString(item.GetBytes());
        }

        if (item.Count == 0)
        {
            return string.Empty;
        }

        return item.Format switch
        {
            SecsItemFormat.Boolean => item.GetBoolean() ? "true" : "false",
            SecsItemFormat.I1 => item.GetI1().ToString(CultureInfo.InvariantCulture),
            SecsItemFormat.I2 => item.GetI2().ToString(CultureInfo.InvariantCulture),
            SecsItemFormat.I4 => item.GetI4().ToString(CultureInfo.InvariantCulture),
            SecsItemFormat.I8 => item.GetI8().ToString(CultureInfo.InvariantCulture),
            SecsItemFormat.U1 => item.GetU1().ToString(CultureInfo.InvariantCulture),
            SecsItemFormat.U2 => item.GetU2().ToString(CultureInfo.InvariantCulture),
            SecsItemFormat.U4 => item.GetU4().ToString(CultureInfo.InvariantCulture),
            SecsItemFormat.U8 => item.GetU8().ToString(CultureInfo.InvariantCulture),
            SecsItemFormat.F4 => item.GetF4().ToString("R", CultureInfo.InvariantCulture),
            SecsItemFormat.F8 => item.GetF8().ToString("R", CultureInfo.InvariantCulture),
            _ => string.Empty
        };
    }
}
