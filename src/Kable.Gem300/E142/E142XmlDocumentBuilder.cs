namespace Kable.Gem300.E142;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Xml.Linq;

/// <summary>
/// Builds SEMI E142 <see cref="XDocument"/> representations from <see cref="E142MapData"/> models.
/// </summary>
internal static class E142XmlDocumentBuilder
{
    private static readonly XNamespace Ns = E142XmlSerializer.NamespaceUri;

    public static XDocument Build(E142MapData mapData)
    {
        var root = new XElement(
            Ns + "MapData",
            new XAttribute("FormatRevision", mapData.FormatRevision));

        var layoutsEl = new XElement(Ns + "Layouts");
        var layoutLookup = new Dictionary<string, E142Layout>(StringComparer.Ordinal);
        for (int i = 0; i < mapData.Layouts.Count; i++)
        {
            E142Layout layout = mapData.Layouts[i];
            layoutLookup[layout.LayoutId] = layout;
            layoutsEl.Add(BuildLayoutElement(layout));
        }

        root.Add(layoutsEl);
        if (mapData.Substrates.Count > 0)
        {
            root.Add(BuildSubstratesElement(mapData.Substrates));
        }

        var mapsEl = new XElement(Ns + "SubstrateMaps");
        for (int i = 0; i < mapData.SubstrateMaps.Count; i++)
        {
            E142SubstrateMap map = mapData.SubstrateMaps[i];
            if (!layoutLookup.TryGetValue(map.LayoutSpecifier, out E142Layout? layout))
            {
                throw new InvalidOperationException(
                    $"SubstrateMap '{map.SubstrateId}' references unknown Layout '{map.LayoutSpecifier}'.");
            }

            mapsEl.Add(BuildSubstrateMapElement(map, layout));
        }

        root.Add(mapsEl);
        return new XDocument(new XDeclaration("1.0", "utf-8", null), root);
    }

    private static XElement BuildLayoutElement(E142Layout layout)
    {
        var layoutEl = new XElement(
            Ns + "Layout",
            new XAttribute("LayoutId", layout.LayoutId),
            new XAttribute("DefaultUnits", layout.DefaultUnits),
            new XAttribute("TopLevel", layout.TopLevel ? "true" : "false"),
            new XElement(
                Ns + "Dimension",
                new XAttribute("X", layout.Columns.ToString(CultureInfo.InvariantCulture)),
                new XAttribute("Y", layout.Rows.ToString(CultureInfo.InvariantCulture))));

        if (layout.DeviceSizeX.HasValue && layout.DeviceSizeY.HasValue)
        {
            layoutEl.Add(new XElement(
                Ns + "DeviceSize",
                new XAttribute("X", layout.DeviceSizeX.Value.ToString("G", CultureInfo.InvariantCulture)),
                new XAttribute("Y", layout.DeviceSizeY.Value.ToString("G", CultureInfo.InvariantCulture))));
        }

        if (layout.StepSizeX.HasValue && layout.StepSizeY.HasValue)
        {
            layoutEl.Add(new XElement(
                Ns + "StepSize",
                new XAttribute("X", layout.StepSizeX.Value.ToString("G", CultureInfo.InvariantCulture)),
                new XAttribute("Y", layout.StepSizeY.Value.ToString("G", CultureInfo.InvariantCulture))));
        }

        return layoutEl;
    }

    private static XElement BuildSubstratesElement(IReadOnlyList<E142Substrate> substrates)
    {
        var el = new XElement(Ns + "Substrates");
        for (int i = 0; i < substrates.Count; i++)
        {
            E142Substrate s = substrates[i];
            var sEl = new XElement(
                Ns + "Substrate",
                new XAttribute("SubstrateId", s.SubstrateId),
                new XAttribute("SubstrateType", s.SubstrateType));
            if (!string.IsNullOrEmpty(s.LotId))
            {
                sEl.Add(new XAttribute("LotId", s.LotId));
            }

            if (s.SlotNumber.HasValue)
            {
                sEl.Add(new XAttribute("SlotNumber", s.SlotNumber.Value.ToString(CultureInfo.InvariantCulture)));
            }

            if (s.GoodDevices.HasValue)
            {
                sEl.Add(new XAttribute("GoodDevices", s.GoodDevices.Value.ToString(CultureInfo.InvariantCulture)));
            }

            el.Add(sEl);
        }

        return el;
    }

    private static XElement BuildSubstrateMapElement(E142SubstrateMap map, E142Layout layout)
    {
        var mapEl = new XElement(
            Ns + "SubstrateMap",
            new XAttribute("SubstrateId", map.SubstrateId),
            new XAttribute("LayoutSpecifier", map.LayoutSpecifier),
            new XAttribute("OriginLocation", map.OriginLocation.ToString()),
            new XAttribute("Orientation", ((int)map.Orientation).ToString(CultureInfo.InvariantCulture)));

        for (int i = 0; i < map.Overlays.Count; i++)
        {
            mapEl.Add(BuildOverlayElement(map.Overlays[i], layout));
        }

        return mapEl;
    }

    private static XElement BuildOverlayElement(E142Overlay overlay, E142Layout layout)
    {
        E142MapAnalyzer.ValidateOverlayDimensions(overlay, layout);
        var overlayEl = new XElement(Ns + "Overlay", new XAttribute("MapName", overlay.MapName));
        if (!string.IsNullOrEmpty(overlay.MapVersion))
        {
            overlayEl.Add(new XAttribute("MapVersion", overlay.MapVersion));
        }

        var binMapEl = new XElement(
            Ns + "BinCodeMap",
            new XAttribute("BinType", FormatBinType(overlay.BinCodeFormat)),
            new XAttribute("NullBin", overlay.NullBin));

        if (overlay.BinDefinitions.Count > 0)
        {
            binMapEl.Add(BuildBinDefinitionsElement(overlay.BinDefinitions));
        }

        for (int r = 0; r < overlay.BinRows.Count; r++)
        {
            binMapEl.Add(new XElement(
                Ns + "BinCode",
                E142BinGridParser.FormatRow(overlay.BinRows[r], overlay.BinCodeFormat)));
        }

        overlayEl.Add(binMapEl);
        if (overlay.ReferenceDevices is { Count: > 0 })
        {
            overlayEl.Add(BuildReferenceDevicesElement(overlay.ReferenceDevices));
        }

        return overlayEl;
    }

    private static XElement BuildBinDefinitionsElement(IReadOnlyList<E142BinDefinition> defs)
    {
        var el = new XElement(Ns + "BinDefinitions");
        for (int i = 0; i < defs.Count; i++)
        {
            E142BinDefinition d = defs[i];
            var dEl = new XElement(Ns + "BinDefinition", new XAttribute("BinCode", d.BinCode));
            if (d.BinCount.HasValue)
            {
                dEl.Add(new XAttribute("BinCount", d.BinCount.Value.ToString(CultureInfo.InvariantCulture)));
            }

            if (!string.IsNullOrEmpty(d.BinQuality))
            {
                dEl.Add(new XAttribute("BinQuality", d.BinQuality));
            }

            if (!string.IsNullOrEmpty(d.BinDescription))
            {
                dEl.Add(new XAttribute("BinDescription", d.BinDescription));
            }

            if (d.Pick.HasValue)
            {
                dEl.Add(new XAttribute("Pick", d.Pick.Value ? "true" : "false"));
            }

            el.Add(dEl);
        }

        return el;
    }

    private static XElement BuildReferenceDevicesElement(IReadOnlyList<E142ReferenceDevice> refs)
    {
        var el = new XElement(Ns + "ReferenceDevices");
        for (int i = 0; i < refs.Count; i++)
        {
            el.Add(new XElement(
                Ns + "ReferenceDevice",
                new XAttribute("Name", refs[i].Name),
                new XAttribute("X", refs[i].X.ToString(CultureInfo.InvariantCulture)),
                new XAttribute("Y", refs[i].Y.ToString(CultureInfo.InvariantCulture))));
        }

        return el;
    }

    private static string FormatBinType(E142BinCodeFormat format) => format switch
    {
        E142BinCodeFormat.Ascii => "Ascii",
        E142BinCodeFormat.Hexadecimal => "HexaDecimal",
        E142BinCodeFormat.Decimal => "Decimal",
        E142BinCodeFormat.Integer2 => "Integer2",
        _ => throw new FormatException($"Unsupported BinCodeFormat '{format}'.")
    };
}
