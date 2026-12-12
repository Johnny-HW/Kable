namespace Kable.Gem300.E142;

using System;
using System.Collections.Generic;

/// <summary>
/// Top-level SEMI E142 substrate mapping document.
/// </summary>
public sealed record E142MapData(
    IReadOnlyList<E142Layout> Layouts,
    IReadOnlyList<E142Substrate> Substrates,
    IReadOnlyList<E142SubstrateMap> SubstrateMaps,
    string FormatRevision = "E142-1.V0805");

/// <summary>
/// Physical grid dimensions and die stepping geometry for a substrate map layout.
/// </summary>
public sealed record E142Layout(
    string LayoutId,
    int Columns,
    int Rows,
    string DefaultUnits = "mm",
    double? DeviceSizeX = null,
    double? DeviceSizeY = null,
    double? StepSizeX = null,
    double? StepSizeY = null,
    bool TopLevel = true);

/// <summary>
/// Substrate metadata referenced by one or more <see cref="E142SubstrateMap"/> entries.
/// </summary>
public sealed record E142Substrate(
    string SubstrateId,
    string SubstrateType = "Wafer",
    string? LotId = null,
    int? SlotNumber = null,
    int? GoodDevices = null);

/// <summary>
/// Bin code metadata entry describing quality, pickability, and expected die counts.
/// </summary>
public sealed record E142BinDefinition(
    string BinCode,
    int? BinCount = null,
    string? BinQuality = null,
    string? BinDescription = null,
    bool? Pick = null);

/// <summary>
/// Reference device coordinate anchor within a map overlay.
/// </summary>
public sealed record E142ReferenceDevice(string Name, int X, int Y);

/// <summary>
/// Map layer containing a bin code matrix, bin definitions, and reference devices.
/// </summary>
public sealed record E142Overlay(
    string MapName,
    E142BinCodeFormat BinCodeFormat,
    string NullBin,
    IReadOnlyList<IReadOnlyList<string>> BinRows,
    IReadOnlyList<E142BinDefinition> BinDefinitions,
    IReadOnlyList<E142ReferenceDevice>? ReferenceDevices = null,
    string? MapVersion = null);

/// <summary>
/// Substrate-specific map binding a <see cref="E142Layout"/>, origin, orientation, and overlays.
/// </summary>
public sealed record E142SubstrateMap(
    string SubstrateId,
    string LayoutSpecifier,
    E142OriginLocation OriginLocation,
    E142Orientation Orientation,
    IReadOnlyList<E142Overlay> Overlays)
{
    public E142Overlay? FindOverlay(string? mapName = null)
    {
        if (Overlays.Count == 0)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(mapName))
        {
            return Overlays[0];
        }

        for (int i = 0; i < Overlays.Count; i++)
        {
            if (string.Equals(Overlays[i].MapName, mapName, StringComparison.Ordinal))
            {
                return Overlays[i];
            }
        }

        return null;
    }
}

/// <summary>
/// Aggregated die count summary computed from an <see cref="E142Overlay"/>.
/// </summary>
public sealed record E142MapStatistics(
    int TotalSites,
    int ActiveDies,
    int NullDies,
    int PassDies,
    int FailDies,
    int OtherDies,
    IReadOnlyDictionary<string, int> CountsByBinCode);
