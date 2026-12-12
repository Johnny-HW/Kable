namespace Kable.Gem300.E142;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem300.E39;
using Kable.Gem300.E90;
using Kable.Hsms.Secs2;

/// <summary>
/// Projects SEMI E142 substrate map metadata and die-count statistics into <see cref="E90SubstrateManager"/>
/// and E39 OSS <c>"Substrate"</c> attributes without altering E90 internals.
/// </summary>
public sealed class E142E90Bridge
{
    private readonly E90SubstrateManager _substrates;
    private readonly IE39ObjectStore _objectStore;

    public E142E90Bridge(E90SubstrateManager substrates, E39ObjectServiceManager objectServices)
        : this(substrates, (objectServices ?? throw new ArgumentNullException(nameof(objectServices))).Store)
    {
    }

    public E142E90Bridge(E90SubstrateManager substrates, IE39ObjectStore objectStore)
    {
        _substrates = substrates ?? throw new ArgumentNullException(nameof(substrates));
        _objectStore = objectStore ?? throw new ArgumentNullException(nameof(objectStore));
    }

    public bool TryProject(
        E142MapData mapData,
        string substrateId,
        out E142MapStatistics? statistics,
        string? overlayName = null)
    {
        ArgumentNullException.ThrowIfNull(mapData);
        ArgumentException.ThrowIfNullOrWhiteSpace(substrateId);

        statistics = null;
        if (!_substrates.TryGetSubstrate(substrateId, out E90Substrate? substrate))
        {
            return false;
        }

        (E142SubstrateMap map, E142Layout layout, E142Overlay overlay, E142MapStatistics stats) = ResolveMap(mapData, substrateId, overlayName);
        E142Substrate? meta = FindSubstrateMetadata(mapData, substrateId);

        Dictionary<string, SecsItem> attrs = BuildProjectionAttributes(map, layout, overlay, stats, meta);
        substrate.SetAttributes(attrs);
        ProjectToE39Record(substrateId, attrs);
        statistics = stats;
        return true;
    }

    public async Task<E90Substrate> ProjectOrCreateAsync(
        E142MapData mapData,
        string substrateId,
        string initialLocationId,
        string? overlayName = null,
        string? sourceCarrierId = null,
        int? sourceSlot = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(mapData);
        ArgumentException.ThrowIfNullOrWhiteSpace(substrateId);
        ArgumentException.ThrowIfNullOrWhiteSpace(initialLocationId);

        if (!_substrates.TryGetSubstrate(substrateId, out E90Substrate? substrate))
        {
            E142Substrate? meta = FindSubstrateMetadata(mapData, substrateId);
            substrate = await _substrates.CreateSubstrateAsync(
                substrateId,
                initialLocationId,
                lotId: meta?.LotId,
                sourceCarrierId: sourceCarrierId,
                sourceSlot: sourceSlot ?? meta?.SlotNumber,
                ct: ct).ConfigureAwait(false);
        }

        TryProject(mapData, substrateId, out _, overlayName);
        return substrate;
    }

    private void ProjectToE39Record(string substrateId, Dictionary<string, SecsItem> attrs)
    {
        if (!_objectStore.TryGet("Substrate", substrateId, out E39ObjectRecord? record))
        {
            return;
        }

        foreach (KeyValuePair<string, SecsItem> kvp in attrs)
        {
            record.SetStaticAttribute(kvp.Key, kvp.Value, readOnly: true);
        }
    }

    private static (E142SubstrateMap Map, E142Layout Layout, E142Overlay Overlay, E142MapStatistics Stats) ResolveMap(
        E142MapData mapData,
        string substrateId,
        string? overlayName)
    {
        E142SubstrateMap? map = null;
        for (int i = 0; i < mapData.SubstrateMaps.Count; i++)
        {
            if (string.Equals(mapData.SubstrateMaps[i].SubstrateId, substrateId, StringComparison.Ordinal))
            {
                map = mapData.SubstrateMaps[i];
                break;
            }
        }

        if (map is null)
        {
            throw new KeyNotFoundException($"No SubstrateMap found for SubstrateId '{substrateId}'.");
        }

        E142Layout? layout = null;
        for (int i = 0; i < mapData.Layouts.Count; i++)
        {
            if (string.Equals(mapData.Layouts[i].LayoutId, map.LayoutSpecifier, StringComparison.Ordinal))
            {
                layout = mapData.Layouts[i];
                break;
            }
        }

        if (layout is null)
        {
            throw new KeyNotFoundException($"Layout '{map.LayoutSpecifier}' referenced by SubstrateMap '{substrateId}' was not found.");
        }

        E142Overlay overlay = map.FindOverlay(overlayName)
            ?? throw new KeyNotFoundException($"Overlay '{overlayName ?? "<default>"}' was not found on SubstrateMap '{substrateId}'.");

        E142MapStatistics stats = E142MapAnalyzer.ComputeStatistics(overlay, layout);
        return (map, layout, overlay, stats);
    }

    private static E142Substrate? FindSubstrateMetadata(E142MapData mapData, string substrateId)
    {
        for (int i = 0; i < mapData.Substrates.Count; i++)
        {
            if (string.Equals(mapData.Substrates[i].SubstrateId, substrateId, StringComparison.Ordinal))
            {
                return mapData.Substrates[i];
            }
        }

        return null;
    }

    private static Dictionary<string, SecsItem> BuildProjectionAttributes(
        E142SubstrateMap map,
        E142Layout layout,
        E142Overlay overlay,
        E142MapStatistics stats,
        E142Substrate? meta)
    {
        var binPairs = new SecsItem[stats.CountsByBinCode.Count];
        int idx = 0;
        foreach (KeyValuePair<string, int> kvp in stats.CountsByBinCode)
        {
            binPairs[idx++] = SecsItem.L(SecsItem.A(kvp.Key), SecsItem.U4((uint)kvp.Value));
        }

        var attrs = new Dictionary<string, SecsItem>(StringComparer.Ordinal)
        {
            ["MapLayoutId"] = SecsItem.A(map.LayoutSpecifier),
            ["MapName"] = SecsItem.A(overlay.MapName),
            ["MapOriginLocation"] = SecsItem.A(map.OriginLocation.ToString()),
            ["MapOrientation"] = SecsItem.U2((ushort)map.Orientation),
            ["MapRows"] = SecsItem.U4((uint)layout.Rows),
            ["MapColumns"] = SecsItem.U4((uint)layout.Columns),
            ["MapTotalDies"] = SecsItem.U4((uint)stats.TotalSites),
            ["MapActiveDies"] = SecsItem.U4((uint)stats.ActiveDies),
            ["MapPassDies"] = SecsItem.U4((uint)stats.PassDies),
            ["MapFailDies"] = SecsItem.U4((uint)stats.FailDies),
            ["MapNullDies"] = SecsItem.U4((uint)stats.NullDies),
            ["MapBinCounts"] = SecsItem.L(binPairs),
            ["MapOverlayCount"] = SecsItem.U4((uint)map.Overlays.Count)
        };

        if (meta is not null && !string.IsNullOrEmpty(meta.SubstrateType))
        {
            attrs["SubstrateType"] = SecsItem.A(meta.SubstrateType);
        }

        return attrs;
    }
}
