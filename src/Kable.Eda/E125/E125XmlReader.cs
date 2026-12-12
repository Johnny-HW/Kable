namespace Kable.Eda.E125;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Xml;
using System.Xml.Linq;

internal static class E125XmlReader
{
    public static E125EquipmentModel Deserialize(string xml)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(xml);
        using var stringReader = new StringReader(xml);
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreWhitespace = true,
            IgnoreComments = true
        };

        XDocument doc;
        try
        {
            using var xmlReader = XmlReader.Create(stringReader, settings);
            doc = XDocument.Load(xmlReader);
        }
        catch (XmlException ex)
        {
            throw new FormatException($"Invalid E125 XML document: {ex.Message}", ex);
        }

        XElement? root = doc.Root;
        if (root is null || !string.Equals(root.Name.LocalName, "EquipmentModel", StringComparison.Ordinal))
        {
            throw new FormatException("E125 XML root element must be <EquipmentModel>.");
        }

        string equipmentId = RequireAttribute(root, "EquipmentId");
        string modelName = RequireAttribute(root, "ModelName");
        string swRev = RequireAttribute(root, "SoftwareRevision");
        string schemaVer = (string?)root.Attribute("SchemaVersion") ?? "SEMI-E125-0706";
        Dictionary<string, string> metadata = ReadDictionary(FindChild(root, "Metadata"), "Entry");
        XElement nodeElement = FindChild(root, "ModuleNode")
            ?? throw new FormatException("E125 XML <EquipmentModel> must contain a <ModuleNode>.");

        return new E125EquipmentModel(equipmentId, modelName, swRev, DeserializeNode(nodeElement), schemaVer, metadata);
    }

    private static E125ModuleNode DeserializeNode(XElement el)
    {
        string nodeId = RequireAttribute(el, "NodeId");
        string name = RequireAttribute(el, "Name");
        string typeName = RequireAttribute(el, "TypeName");
        Dictionary<string, string> attrs = ReadDictionary(FindChild(el, "Attributes"), "Attribute");
        List<E125ParameterDefinition> parameters = ReadParameters(FindChild(el, "Parameters"));
        List<E125EventDefinition> events = ReadEvents(FindChild(el, "Events"));
        List<E125ExceptionDefinition> exceptions = ReadExceptions(FindChild(el, "Exceptions"));
        List<E125ModuleNode> children = [];

        if (FindChild(el, "Children") is { } childrenEl)
        {
            foreach (XElement child in childrenEl.Elements())
            {
                if (string.Equals(child.Name.LocalName, "ModuleNode", StringComparison.Ordinal))
                {
                    children.Add(DeserializeNode(child));
                }
            }
        }

        return new E125ModuleNode(nodeId, name, typeName, parameters, events, exceptions, children, attrs);
    }

    private static List<E125ParameterDefinition> ReadParameters(XElement? container)
    {
        List<E125ParameterDefinition> parameters = [];
        if (container is null)
        {
            return parameters;
        }

        foreach (XElement p in container.Elements())
        {
            if (!Enum.TryParse((string?)p.Attribute("Kind"), ignoreCase: false, out E125ParameterKind kind))
            {
                kind = E125ParameterKind.StatusVariable;
            }

            parameters.Add(new E125ParameterDefinition(
                RequireAttribute(p, "Id"),
                RequireAttribute(p, "Name"),
                RequireAttribute(p, "DataType"),
                kind,
                (string?)p.Attribute("Units") ?? string.Empty,
                (string?)p.Attribute("DefaultValue"),
                (string?)p.Attribute("MinValue"),
                (string?)p.Attribute("MaxValue"),
                (string?)p.Attribute("Description") ?? string.Empty));
        }

        return parameters;
    }

    private static List<E125EventDefinition> ReadEvents(XElement? container)
    {
        List<E125EventDefinition> events = [];
        if (container is null)
        {
            return events;
        }

        foreach (XElement ev in container.Elements())
        {
            List<string> paramIds = [];
            foreach (XElement pref in ev.Elements())
            {
                if (string.Equals(pref.Name.LocalName, "ParameterRef", StringComparison.Ordinal))
                {
                    paramIds.Add(RequireAttribute(pref, "Id"));
                }
            }

            bool enabled = !string.Equals((string?)ev.Attribute("EnabledByDefault"), "false", StringComparison.OrdinalIgnoreCase);
            events.Add(new E125EventDefinition(
                RequireAttribute(ev, "Id"),
                RequireAttribute(ev, "Name"),
                paramIds,
                enabled,
                (string?)ev.Attribute("Description") ?? string.Empty));
        }

        return events;
    }

    private static List<E125ExceptionDefinition> ReadExceptions(XElement? container)
    {
        List<E125ExceptionDefinition> exceptions = [];
        if (container is null)
        {
            return exceptions;
        }

        foreach (XElement ex in container.Elements())
        {
            int severity = int.Parse(RequireAttribute(ex, "SeverityCode"), NumberStyles.Integer, CultureInfo.InvariantCulture);
            exceptions.Add(new E125ExceptionDefinition(
                RequireAttribute(ex, "Id"),
                RequireAttribute(ex, "Name"),
                severity,
                RequireAttribute(ex, "Message"),
                (string?)ex.Attribute("SetEventId"),
                (string?)ex.Attribute("ClearEventId"),
                (string?)ex.Attribute("Description") ?? string.Empty));
        }

        return exceptions;
    }

    private static Dictionary<string, string> ReadDictionary(XElement? container, string itemLocalName)
    {
        Dictionary<string, string> dict = new(StringComparer.Ordinal);
        if (container is null)
        {
            return dict;
        }

        foreach (XElement item in container.Elements())
        {
            if (string.Equals(item.Name.LocalName, itemLocalName, StringComparison.Ordinal))
            {
                dict[RequireAttribute(item, "Key")] = (string?)item.Attribute("Value") ?? string.Empty;
            }
        }

        return dict;
    }

    private static XElement? FindChild(XElement parent, string localName)
    {
        foreach (XElement child in parent.Elements())
        {
            if (string.Equals(child.Name.LocalName, localName, StringComparison.Ordinal))
            {
                return child;
            }
        }

        return null;
    }

    private static string RequireAttribute(XElement el, string name)
        => (string?)el.Attribute(name) ?? throw new FormatException($"Missing required E125 XML attribute '{name}' on <{el.Name.LocalName}>.");
}
