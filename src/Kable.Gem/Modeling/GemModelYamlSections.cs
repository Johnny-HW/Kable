namespace Kable.Gem.Modeling;

using System;
using System.Collections.Generic;
using Kable.Gem.Models;
using YamlDotNet.RepresentationModel;

using static GemModelYamlPrimitives;

internal static class GemModelYamlSections
{
    public static List<GemModelEvent> ParseEvents(YamlMappingNode root)
    {
        if (!TryGetChild(root, "ceids", out YamlNode node)) { return []; }
        YamlSequenceNode seq = RequireSequence(node, "ceids");
        List<GemModelEvent> list = new(seq.Children.Count);
        for (int i = 0; i < seq.Children.Count; i++)
        {
            string ctx = $"ceids[{i}]";
            YamlMappingNode item = RequireMapping(seq.Children[i], ctx);
            GemId ceid = RequireGemId(item, $"{ctx}.ceid", "ceid", "id");
            string name = RequireNonEmptyField(item, $"{ctx}.name", "name");
            bool enabled = !TryGetChildAny(item, out YamlNode enNode, "enabled", "enabledByDefault") ||
                           ParseBool(enNode, $"{ctx}.enabled");
            list.Add(new GemModelEvent(ceid, name, enabled));
        }

        return list;
    }

    public static List<GemModelReport> ParseReports(YamlMappingNode root)
    {
        if (!TryGetChild(root, "reports", out YamlNode node)) { return []; }
        if (node is YamlMappingNode map)
        {
            List<GemModelReport> mapped = new(map.Children.Count);
            foreach (KeyValuePair<YamlNode, YamlNode> entry in map.Children)
            {
                GemId rptid = ParseGemId(entry.Key, "reports.key");
                mapped.Add(new GemModelReport(rptid, ParseGemIdList(entry.Value, $"reports[{rptid}]")));
            }

            return mapped;
        }

        YamlSequenceNode seq = RequireSequence(node, "reports");
        List<GemModelReport> list = new(seq.Children.Count);
        for (int i = 0; i < seq.Children.Count; i++)
        {
            string ctx = $"reports[{i}]";
            YamlMappingNode item = RequireMapping(seq.Children[i], ctx);
            GemId rptid = RequireGemId(item, $"{ctx}.rptid", "rptid", "id");
            List<GemId> vids = TryGetChildAny(item, out YamlNode vidsNode, "vids", "variableIds")
                ? ParseGemIdList(vidsNode, $"{ctx}.vids")
                : [];
            list.Add(new GemModelReport(rptid, vids));
        }

        return list;
    }

    public static List<GemModelEventLink> ParseEventLinks(YamlMappingNode root)
    {
        if (!TryGetChild(root, "eventLinks", out YamlNode node)) { return []; }
        if (node is YamlMappingNode map)
        {
            List<GemModelEventLink> mapped = new(map.Children.Count);
            foreach (KeyValuePair<YamlNode, YamlNode> entry in map.Children)
            {
                GemId ceid = ParseGemId(entry.Key, "eventLinks.key");
                mapped.Add(new GemModelEventLink(ceid, ParseGemIdList(entry.Value, $"eventLinks[{ceid}]")));
            }

            return mapped;
        }

        YamlSequenceNode seq = RequireSequence(node, "eventLinks");
        List<GemModelEventLink> list = new(seq.Children.Count);
        for (int i = 0; i < seq.Children.Count; i++)
        {
            string ctx = $"eventLinks[{i}]";
            YamlMappingNode item = RequireMapping(seq.Children[i], ctx);
            GemId ceid = RequireGemId(item, $"{ctx}.ceid", "ceid", "id");
            List<GemId> rptids = TryGetChildAny(item, out YamlNode rptNode, "rptids", "reportIds")
                ? ParseGemIdList(rptNode, $"{ctx}.rptids")
                : [];
            list.Add(new GemModelEventLink(ceid, rptids));
        }

        return list;
    }

    public static List<GemModelAlarm> ParseAlarms(YamlMappingNode root)
    {
        if (!TryGetChild(root, "alarms", out YamlNode node)) { return []; }
        YamlSequenceNode seq = RequireSequence(node, "alarms");
        List<GemModelAlarm> list = new(seq.Children.Count);
        for (int i = 0; i < seq.Children.Count; i++)
        {
            string ctx = $"alarms[{i}]";
            YamlMappingNode item = RequireMapping(seq.Children[i], ctx);
            GemId id = RequireGemId(item, $"{ctx}.id", "id", "alid");
            string text = RequireNonEmptyField(item, $"{ctx}.text", "text", "name");
            byte code = TryGetChild(item, "code", out YamlNode codeNode) ? ParseByte(codeNode, $"{ctx}.code") : (byte)0;
            bool enabled = !TryGetChildAny(item, out YamlNode enNode, "enabled", "enabledByDefault") ||
                           ParseBool(enNode, $"{ctx}.enabled");
            GemId? setCeid = TryGetChild(item, "setEventId", out YamlNode setNode)
                ? ParseGemId(setNode, $"{ctx}.setEventId")
                : (GemId?)null;
            GemId? clrCeid = TryGetChild(item, "clearEventId", out YamlNode clrNode)
                ? ParseGemId(clrNode, $"{ctx}.clearEventId")
                : (GemId?)null;
            list.Add(new GemModelAlarm(id, text, code, enabled, setCeid, clrCeid));
        }

        return list;
    }

    public static List<GemModelRemoteCommand> ParseRemoteCommands(YamlMappingNode root)
    {
        if (!TryGetChild(root, "remoteCommands", out YamlNode node)) { return []; }
        YamlSequenceNode seq = RequireSequence(node, "remoteCommands");
        List<GemModelRemoteCommand> list = new(seq.Children.Count);
        for (int i = 0; i < seq.Children.Count; i++)
        {
            string ctx = $"remoteCommands[{i}]";
            if (seq.Children[i] is YamlScalarNode scalar)
            {
                list.Add(new GemModelRemoteCommand(RequireNonEmptyScalar(scalar, ctx)));
                continue;
            }

            YamlMappingNode item = RequireMapping(seq.Children[i], ctx);
            string name = RequireNonEmptyField(item, $"{ctx}.name", "name", "command");
            string desc = TryGetChild(item, "description", out YamlNode descNode)
                ? RequireScalar(descNode, $"{ctx}.description")
                : string.Empty;
            List<string>? parameters = TryGetChild(item, "parameters", out YamlNode paramNode)
                ? ParseStringList(paramNode, $"{ctx}.parameters")
                : null;
            list.Add(new GemModelRemoteCommand(name, desc, parameters));
        }

        return list;
    }

    public static Dictionary<string, GemId> ParseRoles(YamlMappingNode root)
    {
        var roles = new Dictionary<string, GemId>(StringComparer.Ordinal);
        if (!TryGetChild(root, "roles", out YamlNode node)) { return roles; }
        YamlMappingNode map = RequireMapping(node, "roles");
        foreach (KeyValuePair<YamlNode, YamlNode> entry in map.Children)
        {
            string roleKey = RequireNonEmptyScalar(entry.Key, "roles.key");
            roles[roleKey] = ParseGemId(entry.Value, $"roles[{roleKey}]");
        }

        return roles;
    }

    public static Gem300ModelMetadata ParseGem300(YamlNode node)
    {
        YamlMappingNode map = RequireMapping(node, "gem300");
        return new Gem300ModelMetadata
        {
            ObjectTypes = ParseGem300ObjectTypes(map),
            LoadPorts = ParseGem300LoadPorts(map),
            ProcessModules = ParseGem300ProcessModules(map)
        };
    }

    private static List<Gem300ObjectTypeMetadata> ParseGem300ObjectTypes(YamlMappingNode map)
    {
        List<Gem300ObjectTypeMetadata> objectTypes = [];
        if (!TryGetChild(map, "objectTypes", out YamlNode objNode)) { return objectTypes; }
        YamlSequenceNode seq = RequireSequence(objNode, "gem300.objectTypes");
        for (int i = 0; i < seq.Children.Count; i++)
        {
            string ctx = $"gem300.objectTypes[{i}]";
            if (seq.Children[i] is YamlScalarNode scalar)
            {
                objectTypes.Add(new Gem300ObjectTypeMetadata(RequireNonEmptyScalar(scalar, ctx)));
                continue;
            }

            YamlMappingNode item = RequireMapping(seq.Children[i], ctx);
            string typeName = RequireNonEmptyField(item, $"{ctx}.typeName", "typeName", "name");
            List<string>? attrs = TryGetChild(item, "attributes", out YamlNode attrNode)
                ? ParseStringList(attrNode, $"{ctx}.attributes")
                : null;
            objectTypes.Add(new Gem300ObjectTypeMetadata(typeName, attrs));
        }

        return objectTypes;
    }

    private static List<Gem300LoadPortMetadata> ParseGem300LoadPorts(YamlMappingNode map)
    {
        List<Gem300LoadPortMetadata> loadPorts = [];
        if (!TryGetChild(map, "loadPorts", out YamlNode lpNode)) { return loadPorts; }
        YamlSequenceNode seq = RequireSequence(lpNode, "gem300.loadPorts");
        for (int i = 0; i < seq.Children.Count; i++)
        {
            string ctx = $"gem300.loadPorts[{i}]";
            YamlMappingNode item = RequireMapping(seq.Children[i], ctx);
            string portId = RequireNonEmptyField(item, $"{ctx}.portId", "portId", "id");
            byte portNum = TryGetChild(item, "portNumber", out YamlNode pn)
                ? ParseByte(pn, $"{ctx}.portNumber")
                : (byte)(i + 1);
            int cap = TryGetChild(item, "capacity", out YamlNode capNode)
                ? ParseInt(capNode, $"{ctx}.capacity")
                : 25;
            string mode = TryGetChild(item, "accessMode", out YamlNode modeNode)
                ? RequireNonEmptyScalar(modeNode, $"{ctx}.accessMode")
                : "Auto";
            loadPorts.Add(new Gem300LoadPortMetadata(portId, portNum, cap, mode));
        }

        return loadPorts;
    }

    private static List<Gem300ProcessModuleMetadata> ParseGem300ProcessModules(YamlMappingNode map)
    {
        List<Gem300ProcessModuleMetadata> processModules = [];
        if (!TryGetChild(map, "processModules", out YamlNode pmNode)) { return processModules; }
        YamlSequenceNode seq = RequireSequence(pmNode, "gem300.processModules");
        for (int i = 0; i < seq.Children.Count; i++)
        {
            string ctx = $"gem300.processModules[{i}]";
            YamlMappingNode item = RequireMapping(seq.Children[i], ctx);
            string modId = RequireNonEmptyField(item, $"{ctx}.moduleId", "moduleId", "id");
            string name = TryGetChild(item, "name", out YamlNode nameNode)
                ? RequireScalar(nameNode, $"{ctx}.name")
                : string.Empty;
            int cap = TryGetChild(item, "capacity", out YamlNode capNode)
                ? ParseInt(capNode, $"{ctx}.capacity")
                : 1;
            processModules.Add(new Gem300ProcessModuleMetadata(modId, name, cap));
        }

        return processModules;
    }
}
