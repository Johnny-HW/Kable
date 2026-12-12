namespace Kable.Gem300.E142;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Xml;
using System.Xml.Linq;

/// <summary>
/// Reads and validates SEMI E142 <see cref="XDocument"/> elements into <see cref="E142MapData"/> models.
/// </summary>
internal static class E142XmlDocumentReader
{
    private static readonly XNamespace Ns = E142XmlSerializer.NamespaceUri;

    public static E142MapData Read(XDocument doc)
    {
        XElement? root = doc.Root;
        if (root is null || root.Name != Ns + "MapData")
        {
            throw new FormatException($"Expected root element '{E142XmlSerializer.NamespaceUri}:MapData'.");
        }

        string formatRevision = (string?)root.Attribute("FormatRevision") ?? "E142-1.V0805";
        List<E142Layout> layouts = ReadLayouts(root);
        var layoutLookup = new Dictionary<string, E142Layout>(layouts.Count, StringComparer.Ordinal);
        for (int i = 0; i < layouts.Count; i++)
        {
            layoutLookup[layouts[i].LayoutId] = layouts[i];
        }

        List<E142Substrate> substrates = ReadSubstrates(root);
        List<E142SubstrateMap> maps = ReadSubstrateMaps(root, layoutLookup);
        return new E142MapData(layouts, substrates, maps, formatRevision);
    }

    private static List<E142Layout> ReadLayouts(XElement root)
    {
        XElement layoutsEl = root.Element(Ns + "Layouts")
            ?? throw new FormatException("Missing required <Layouts> element.");

        var layouts = new List<E142Layout>();
        foreach (XElement el in layoutsEl.Elements(Ns + "Layout"))
        {
            string layoutId = RequireAttr(el, "LayoutId");
            XElement dim = el.Element(Ns + "Dimension")
                ?? throw new FormatException($"Layout '{layoutId}' is missing <Dimension>.");
            int cols = ParsePositiveInt(RequireAttr(dim, "X"), "Dimension.X");
            int rows = ParsePositiveInt(RequireAttr(dim, "Y"), "Dimension.Y");

            string defaultUnits = (string?)el.Attribute("DefaultUnits") ?? "mm";
            bool topLevel = ParseOptionalBool((string?)el.Attribute("TopLevel")) ?? true;
            (double? devX, double? devY) = ReadOptionalPair(el.Element(Ns + "DeviceSize"));
            (double? stepX, double? stepY) = ReadOptionalPair(el.Element(Ns + "StepSize"));

            layouts.Add(new E142Layout(layoutId, cols, rows, defaultUnits, devX, devY, stepX, stepY, topLevel));
        }

        if (layouts.Count == 0)
        {
            throw new FormatException("<Layouts> must contain at least one <Layout>.");
        }

        return layouts;
    }

    private static List<E142Substrate> ReadSubstrates(XElement root)
    {
        var list = new List<E142Substrate>();
        XElement? substratesEl = root.Element(Ns + "Substrates");
        if (substratesEl is null)
        {
            return list;
        }

        foreach (XElement el in substratesEl.Elements(Ns + "Substrate"))
        {
            string id = RequireAttr(el, "SubstrateId");
            string type = (string?)el.Attribute("SubstrateType") ?? "Wafer";
            string? lotId = (string?)el.Attribute("LotId");
            int? slot = ParseOptionalInt((string?)el.Attribute("SlotNumber"));
            int? good = ParseOptionalInt((string?)el.Attribute("GoodDevices"));
            list.Add(new E142Substrate(id, type, lotId, slot, good));
        }

        return list;
    }

    private static List<E142SubstrateMap> ReadSubstrateMaps(XElement root, Dictionary<string, E142Layout> layouts)
    {
        XElement mapsEl = root.Element(Ns + "SubstrateMaps")
            ?? throw new FormatException("Missing required <SubstrateMaps> element.");

        var maps = new List<E142SubstrateMap>();
        foreach (XElement el in mapsEl.Elements(Ns + "SubstrateMap"))
        {
            string substrateId = RequireAttr(el, "SubstrateId");
            string layoutSpec = RequireAttr(el, "LayoutSpecifier");
            if (!layouts.TryGetValue(layoutSpec, out E142Layout? layout))
            {
                throw new FormatException($"SubstrateMap '{substrateId}' references unknown Layout '{layoutSpec}'.");
            }

            E142OriginLocation origin = ParseOriginLocation(RequireAttr(el, "OriginLocation"));
            E142Orientation orientation = ParseOrientation(RequireAttr(el, "Orientation"));
            var overlays = new List<E142Overlay>();
            foreach (XElement overlayEl in el.Elements(Ns + "Overlay"))
            {
                overlays.Add(ReadOverlay(overlayEl, layout));
            }

            if (overlays.Count == 0)
            {
                throw new FormatException($"SubstrateMap '{substrateId}' must contain at least one <Overlay>.");
            }

            maps.Add(new E142SubstrateMap(substrateId, layoutSpec, origin, orientation, overlays));
        }

        if (maps.Count == 0)
        {
            throw new FormatException("<SubstrateMaps> must contain at least one <SubstrateMap>.");
        }

        return maps;
    }

    private static E142Overlay ReadOverlay(XElement overlayEl, E142Layout layout)
    {
        string mapName = RequireAttr(overlayEl, "MapName");
        string? mapVersion = (string?)overlayEl.Attribute("MapVersion");
        XElement binCodeMap = overlayEl.Element(Ns + "BinCodeMap")
            ?? throw new FormatException($"Overlay '{mapName}' is missing <BinCodeMap>.");

        E142BinCodeFormat format = ParseBinFormat(RequireAttr(binCodeMap, "BinType"));
        string nullBin = RequireAttr(binCodeMap, "NullBin");
        E142BinGridParser.ValidateBinCode(nullBin, format);

        var defs = new List<E142BinDefinition>();
        XElement? defsEl = binCodeMap.Element(Ns + "BinDefinitions");
        if (defsEl is not null)
        {
            foreach (XElement defEl in defsEl.Elements(Ns + "BinDefinition"))
            {
                string code = RequireAttr(defEl, "BinCode");
                E142BinGridParser.ValidateBinCode(code, format);
                defs.Add(new E142BinDefinition(
                    code,
                    ParseOptionalInt((string?)defEl.Attribute("BinCount")),
                    (string?)defEl.Attribute("BinQuality"),
                    (string?)defEl.Attribute("BinDescription"),
                    ParseOptionalBool((string?)defEl.Attribute("Pick"))));
            }
        }

        var rows = new List<IReadOnlyList<string>>(layout.Rows);
        foreach (XElement binCodeEl in binCodeMap.Elements(Ns + "BinCode"))
        {
            rows.Add(E142BinGridParser.ParseRow(binCodeEl.Value, layout.Columns, format));
        }

        if (rows.Count != layout.Rows)
        {
            throw new FormatException($"Overlay '{mapName}' expected {layout.Rows} <BinCode> rows, found {rows.Count}.");
        }

        List<E142ReferenceDevice>? refs = ReadReferenceDevices(overlayEl);
        return new E142Overlay(mapName, format, nullBin, rows, defs, refs, mapVersion);
    }

    private static List<E142ReferenceDevice>? ReadReferenceDevices(XElement overlayEl)
    {
        XElement? refsEl = overlayEl.Element(Ns + "ReferenceDevices");
        if (refsEl is null)
        {
            return null;
        }

        var refs = new List<E142ReferenceDevice>();
        foreach (XElement refEl in refsEl.Elements(Ns + "ReferenceDevice"))
        {
            refs.Add(new E142ReferenceDevice(
                RequireAttr(refEl, "Name"),
                int.Parse(RequireAttr(refEl, "X"), NumberStyles.Integer, CultureInfo.InvariantCulture),
                int.Parse(RequireAttr(refEl, "Y"), NumberStyles.Integer, CultureInfo.InvariantCulture)));
        }

        return refs;
    }

    private static string RequireAttr(XElement el, string name)
    {
        string? value = (string?)el.Attribute(name);
        return string.IsNullOrWhiteSpace(value)
            ? throw new FormatException($"Element <{el.Name.LocalName}> is missing required attribute '{name}'.")
            : value;
    }

    private static int ParsePositiveInt(string text, string context)
    {
        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) || value <= 0)
        {
            throw new FormatException($"{context} must be a positive integer, received '{text}'.");
        }

        return value;
    }

    private static int? ParseOptionalInt(string? text)
        => string.IsNullOrWhiteSpace(text) ? null : int.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture);

    private static bool? ParseOptionalBool(string? text)
        => string.IsNullOrWhiteSpace(text) ? null : XmlConvert.ToBoolean(text);

    private static (double? X, double? Y) ReadOptionalPair(XElement? el)
    {
        if (el is null)
        {
            return (null, null);
        }

        double x = double.Parse(RequireAttr(el, "X"), NumberStyles.Float, CultureInfo.InvariantCulture);
        double y = double.Parse(RequireAttr(el, "Y"), NumberStyles.Float, CultureInfo.InvariantCulture);
        return (x, y);
    }

    private static E142OriginLocation ParseOriginLocation(string value)
        => Enum.TryParse<E142OriginLocation>(value, ignoreCase: true, out E142OriginLocation origin)
            ? origin
            : throw new FormatException($"Invalid OriginLocation '{value}'.");

    private static E142Orientation ParseOrientation(string value)
        => value switch
        {
            "0" => E142Orientation.Deg0,
            "90" => E142Orientation.Deg90,
            "180" => E142Orientation.Deg180,
            "270" => E142Orientation.Deg270,
            _ => throw new FormatException($"Invalid Orientation '{value}'. Expected 0, 90, 180, or 270.")
        };

    private static E142BinCodeFormat ParseBinFormat(string value)
    {
        if (string.Equals(value, "Ascii", StringComparison.OrdinalIgnoreCase))
        {
            return E142BinCodeFormat.Ascii;
        }

        if (string.Equals(value, "Hexadecimal", StringComparison.OrdinalIgnoreCase))
        {
            return E142BinCodeFormat.Hexadecimal;
        }

        if (string.Equals(value, "Decimal", StringComparison.OrdinalIgnoreCase))
        {
            return E142BinCodeFormat.Decimal;
        }

        if (string.Equals(value, "Integer2", StringComparison.OrdinalIgnoreCase))
        {
            return E142BinCodeFormat.Integer2;
        }

        throw new FormatException($"Invalid BinType '{value}'.");
    }
}
