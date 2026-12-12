namespace Kable.Eda.E125;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Xml.Linq;

internal static class E125XmlWriter
{
    internal static readonly XNamespace Ns = "urn:semi-org:xsd.E125.V1.EquipmentModel";

    public static XDocument Serialize(E125EquipmentModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        XElement root = new(
            Ns + "EquipmentModel",
            new XAttribute("EquipmentId", model.EquipmentId),
            new XAttribute("ModelName", model.ModelName),
            new XAttribute("SoftwareRevision", model.SoftwareRevision),
            new XAttribute("SchemaVersion", model.SchemaVersion));

        if (model.Metadata is { Count: > 0 })
        {
            XElement metaElement = new(Ns + "Metadata");
            foreach (KeyValuePair<string, string> kvp in model.Metadata)
            {
                metaElement.Add(new XElement(Ns + "Entry", new XAttribute("Key", kvp.Key), new XAttribute("Value", kvp.Value)));
            }

            root.Add(metaElement);
        }

        root.Add(SerializeNode(model.RootNode));
        return new XDocument(new XDeclaration("1.0", "utf-8", null), root);
    }

    private static XElement SerializeNode(E125ModuleNode node)
    {
        XElement el = new(
            Ns + "ModuleNode",
            new XAttribute("NodeId", node.NodeId),
            new XAttribute("Name", node.Name),
            new XAttribute("TypeName", node.TypeName));

        if (node.Attributes.Count > 0)
        {
            XElement attrs = new(Ns + "Attributes");
            foreach (KeyValuePair<string, string> kvp in node.Attributes)
            {
                attrs.Add(new XElement(Ns + "Attribute", new XAttribute("Key", kvp.Key), new XAttribute("Value", kvp.Value)));
            }

            el.Add(attrs);
        }

        if (node.Parameters.Count > 0)
        {
            XElement parameters = new(Ns + "Parameters");
            for (int i = 0; i < node.Parameters.Count; i++)
            {
                parameters.Add(SerializeParameter(node.Parameters[i]));
            }

            el.Add(parameters);
        }

        if (node.Events.Count > 0)
        {
            XElement events = new(Ns + "Events");
            for (int i = 0; i < node.Events.Count; i++)
            {
                events.Add(SerializeEvent(node.Events[i]));
            }

            el.Add(events);
        }

        if (node.Exceptions.Count > 0)
        {
            XElement exceptions = new(Ns + "Exceptions");
            for (int i = 0; i < node.Exceptions.Count; i++)
            {
                exceptions.Add(SerializeException(node.Exceptions[i]));
            }

            el.Add(exceptions);
        }

        if (node.Children.Count > 0)
        {
            XElement children = new(Ns + "Children");
            for (int i = 0; i < node.Children.Count; i++)
            {
                children.Add(SerializeNode(node.Children[i]));
            }

            el.Add(children);
        }

        return el;
    }

    private static XElement SerializeParameter(E125ParameterDefinition p)
    {
        XElement el = new(
            Ns + "Parameter",
            new XAttribute("Id", p.Id),
            new XAttribute("Name", p.Name),
            new XAttribute("DataType", p.DataType),
            new XAttribute("Kind", p.Kind.ToString()));
        SetOptionalAttr(el, "Units", p.Units);
        SetOptionalAttr(el, "DefaultValue", p.DefaultValue);
        SetOptionalAttr(el, "MinValue", p.MinValue);
        SetOptionalAttr(el, "MaxValue", p.MaxValue);
        SetOptionalAttr(el, "Description", p.Description);
        return el;
    }

    private static XElement SerializeEvent(E125EventDefinition ev)
    {
        XElement el = new(
            Ns + "Event",
            new XAttribute("Id", ev.Id),
            new XAttribute("Name", ev.Name),
            new XAttribute("EnabledByDefault", ev.EnabledByDefault ? "true" : "false"));
        SetOptionalAttr(el, "Description", ev.Description);
        for (int i = 0; i < ev.ParameterIds.Count; i++)
        {
            el.Add(new XElement(Ns + "ParameterRef", new XAttribute("Id", ev.ParameterIds[i])));
        }

        return el;
    }

    private static XElement SerializeException(E125ExceptionDefinition ex)
    {
        XElement el = new(
            Ns + "Exception",
            new XAttribute("Id", ex.Id),
            new XAttribute("Name", ex.Name),
            new XAttribute("SeverityCode", ex.SeverityCode.ToString(CultureInfo.InvariantCulture)),
            new XAttribute("Message", ex.Message));
        SetOptionalAttr(el, "SetEventId", ex.SetEventId);
        SetOptionalAttr(el, "ClearEventId", ex.ClearEventId);
        SetOptionalAttr(el, "Description", ex.Description);
        return el;
    }

    private static void SetOptionalAttr(XElement el, string name, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            el.Add(new XAttribute(name, value));
        }
    }
}
