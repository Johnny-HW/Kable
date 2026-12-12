namespace Kable.Gem300.E142;

using System;
using System.Collections.Generic;

/// <summary>
/// Computes SEMI E142 die-count statistics, coordinate lookups, and overlay merges.
/// </summary>
public static class E142MapAnalyzer
{
    public static E142MapStatistics ComputeStatistics(E142Overlay overlay, E142Layout layout)
    {
        ArgumentNullException.ThrowIfNull(overlay);
        ArgumentNullException.ThrowIfNull(layout);
        ValidateOverlayDimensions(overlay, layout);

        (Dictionary<string, string> qualityMap, Dictionary<string, bool> pickMap) = BuildBinLookup(overlay.BinDefinitions);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        int nullDies = 0;
        int passDies = 0;
        int failDies = 0;
        int otherDies = 0;

        for (int y = 0; y < overlay.BinRows.Count; y++)
        {
            IReadOnlyList<string> row = overlay.BinRows[y];
            for (int x = 0; x < row.Count; x++)
            {
                string code = row[x];
                counts[code] = counts.TryGetValue(code, out int c) ? c + 1 : 1;

                if (string.Equals(code, overlay.NullBin, StringComparison.OrdinalIgnoreCase))
                {
                    nullDies++;
                    continue;
                }

                ClassifyDie(code, qualityMap, pickMap, ref passDies, ref failDies, ref otherDies);
            }
        }

        int total = layout.Rows * layout.Columns;
        return new E142MapStatistics(total, total - nullDies, nullDies, passDies, failDies, otherDies, counts);
    }

    public static bool TryGetGridBinCode(E142Overlay overlay, int column, int row, out string? binCode)
    {
        ArgumentNullException.ThrowIfNull(overlay);
        if (row < 0 || row >= overlay.BinRows.Count)
        {
            binCode = null;
            return false;
        }

        IReadOnlyList<string> rowData = overlay.BinRows[row];
        if (column < 0 || column >= rowData.Count)
        {
            binCode = null;
            return false;
        }

        binCode = rowData[column];
        return true;
    }

    public static bool TryGetDieBinCode(
        E142SubstrateMap map,
        E142Layout layout,
        int x,
        int y,
        out string? binCode,
        string? overlayName = null)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(layout);

        E142Overlay? overlay = map.FindOverlay(overlayName);
        if (overlay is null)
        {
            binCode = null;
            return false;
        }

        (int col, int row) = map.OriginLocation switch
        {
            E142OriginLocation.UpperLeft => (x, y),
            E142OriginLocation.LowerLeft => (x, layout.Rows - 1 - y),
            E142OriginLocation.UpperRight => (layout.Columns - 1 - x, y),
            E142OriginLocation.LowerRight => (layout.Columns - 1 - x, layout.Rows - 1 - y),
            E142OriginLocation.Center => (x + (layout.Columns / 2), (layout.Rows / 2) - y),
            _ => (-1, -1)
        };

        return TryGetGridBinCode(overlay, col, row, out binCode);
    }

    public static E142Overlay MergeOverlays(
        E142Overlay baseOverlay,
        E142Overlay incomingOverlay,
        E142Layout layout,
        string? mergedMapName = null)
    {
        ArgumentNullException.ThrowIfNull(baseOverlay);
        ArgumentNullException.ThrowIfNull(incomingOverlay);
        ArgumentNullException.ThrowIfNull(layout);

        ValidateOverlayDimensions(baseOverlay, layout);
        ValidateOverlayDimensions(incomingOverlay, layout);

        if (baseOverlay.BinCodeFormat != incomingOverlay.BinCodeFormat)
        {
            throw new InvalidOperationException(
                $"Cannot merge overlays with different formats ({baseOverlay.BinCodeFormat} vs {incomingOverlay.BinCodeFormat}).");
        }

        var mergedRows = new string[layout.Rows][];
        for (int y = 0; y < layout.Rows; y++)
        {
            var row = new string[layout.Columns];
            for (int x = 0; x < layout.Columns; x++)
            {
                string incoming = incomingOverlay.BinRows[y][x];
                row[x] = string.Equals(incoming, incomingOverlay.NullBin, StringComparison.OrdinalIgnoreCase)
                    ? baseOverlay.BinRows[y][x]
                    : incoming;
            }

            mergedRows[y] = row;
        }

        var defsByCode = new Dictionary<string, E142BinDefinition>(StringComparer.OrdinalIgnoreCase);
        AddDefinitions(defsByCode, baseOverlay.BinDefinitions);
        AddDefinitions(defsByCode, incomingOverlay.BinDefinitions);

        var refs = new List<E142ReferenceDevice>();
        if (baseOverlay.ReferenceDevices is not null)
        {
            refs.AddRange(baseOverlay.ReferenceDevices);
        }

        if (incomingOverlay.ReferenceDevices is not null)
        {
            refs.AddRange(incomingOverlay.ReferenceDevices);
        }

        return new E142Overlay(
            mergedMapName ?? incomingOverlay.MapName,
            baseOverlay.BinCodeFormat,
            baseOverlay.NullBin,
            mergedRows,
            [.. defsByCode.Values],
            refs.Count > 0 ? refs : null,
            incomingOverlay.MapVersion ?? baseOverlay.MapVersion);
    }

    public static void ValidateOverlayDimensions(E142Overlay overlay, E142Layout layout)
    {
        if (overlay.BinRows.Count != layout.Rows)
        {
            throw new FormatException(
                $"Overlay '{overlay.MapName}' row count {overlay.BinRows.Count} does not match Layout '{layout.LayoutId}' Rows {layout.Rows}.");
        }

        for (int y = 0; y < overlay.BinRows.Count; y++)
        {
            if (overlay.BinRows[y].Count != layout.Columns)
            {
                throw new FormatException(
                    $"Overlay '{overlay.MapName}' row {y} column count {overlay.BinRows[y].Count} does not match Layout '{layout.LayoutId}' Columns {layout.Columns}.");
            }
        }
    }

    private static (Dictionary<string, string> QualityMap, Dictionary<string, bool> PickMap) BuildBinLookup(
        IReadOnlyList<E142BinDefinition> definitions)
    {
        var qualityMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var pickMap = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < definitions.Count; i++)
        {
            E142BinDefinition def = definitions[i];
            if (!string.IsNullOrWhiteSpace(def.BinQuality))
            {
                qualityMap[def.BinCode] = def.BinQuality;
            }

            if (def.Pick.HasValue)
            {
                pickMap[def.BinCode] = def.Pick.Value;
            }
        }

        return (qualityMap, pickMap);
    }

    private static void ClassifyDie(
        string code,
        Dictionary<string, string> qualityMap,
        Dictionary<string, bool> pickMap,
        ref int passDies,
        ref int failDies,
        ref int otherDies)
    {
        if (qualityMap.TryGetValue(code, out string? quality))
        {
            if (string.Equals(quality, "Pass", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(quality, "Good", StringComparison.OrdinalIgnoreCase))
            {
                passDies++;
            }
            else if (string.Equals(quality, "Fail", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(quality, "Bad", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(quality, "Reject", StringComparison.OrdinalIgnoreCase))
            {
                failDies++;
            }
            else
            {
                otherDies++;
            }

            return;
        }

        if (pickMap.TryGetValue(code, out bool pick))
        {
            if (pick)
            {
                passDies++;
            }
            else
            {
                failDies++;
            }

            return;
        }

        otherDies++;
    }

    private static void AddDefinitions(Dictionary<string, E142BinDefinition> target, IReadOnlyList<E142BinDefinition> defs)
    {
        for (int i = 0; i < defs.Count; i++)
        {
            target[defs[i].BinCode] = defs[i];
        }
    }
}
