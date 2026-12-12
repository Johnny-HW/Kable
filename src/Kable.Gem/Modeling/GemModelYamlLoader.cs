namespace Kable.Gem.Modeling;

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Dialects;
using Kable.Gem.Models;
using Kable.Hsms.Secs2;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

using static GemModelYamlPrimitives;
using static GemModelYamlSections;

/// <summary>
/// Loads declarative <see cref="GemModelDocument"/> instances from YAML strings, readers, streams, or files.
/// </summary>
public static class GemModelYamlLoader
{
    private static readonly HashSet<string> KnownRootKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "profile", "modelName", "softwareRevision", "deviceId", "dialect",
        "svids", "dvids", "ecids", "ceids", "reports", "eventLinks",
        "alarms", "remoteCommands", "roles", "gem300"
    };

    public static GemModelDocument Load(string yaml)
    {
        ArgumentNullException.ThrowIfNull(yaml);
        if (string.IsNullOrWhiteSpace(yaml))
        {
            throw new FormatException("GEM model YAML cannot be empty.");
        }

        using var reader = new StringReader(yaml);
        return Load(reader);
    }

    public static GemModelDocument Load(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        return Load(reader);
    }

    public static GemModelDocument LoadFromFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string yaml = File.ReadAllText(path, Encoding.UTF8);
        return Load(yaml);
    }

    public static async Task<GemModelDocument> LoadFromFileAsync(string path, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string yaml = await File.ReadAllTextAsync(path, Encoding.UTF8, ct).ConfigureAwait(false);
        return Load(yaml);
    }

    public static GemModelDocument Load(TextReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        YamlMappingNode root = ParseRootMapping(reader);

        foreach (KeyValuePair<YamlNode, YamlNode> entry in root.Children)
        {
            string key = RequireNonEmptyScalar(entry.Key, "root key");
            if (!KnownRootKeys.Contains(key))
            {
                throw new FormatException($"Unknown GEM model section '{key}' at line {entry.Key.Start.Line}.");
            }
        }

        return new GemModelDocument
        {
            Profile = TryGetChild(root, "profile", out YamlNode profileNode)
                ? ParseEnum<GemModelProfile>(profileNode, "profile")
                : null,
            ModelName = TryGetChild(root, "modelName", out YamlNode modelNode)
                ? RequireNonEmptyScalar(modelNode, "modelName")
                : null,
            SoftwareRevision = TryGetChild(root, "softwareRevision", out YamlNode revNode)
                ? RequireNonEmptyScalar(revNode, "softwareRevision")
                : null,
            DeviceId = TryGetChild(root, "deviceId", out YamlNode devIdNode)
                ? ParseUShort(devIdNode, "deviceId")
                : null,
            Dialect = TryGetChild(root, "dialect", out YamlNode dialectNode)
                ? ParseDialect(dialectNode)
                : null,
            Svids = ParseVariables(root, "svids"),
            Dvids = ParseVariables(root, "dvids"),
            Ecids = ParseEcids(root),
            Ceids = ParseEvents(root),
            Reports = ParseReports(root),
            EventLinks = ParseEventLinks(root),
            Alarms = ParseAlarms(root),
            RemoteCommands = ParseRemoteCommands(root),
            Roles = ParseRoles(root),
            Gem300 = TryGetChild(root, "gem300", out YamlNode g300Node)
                ? ParseGem300(g300Node)
                : null
        };
    }

    private static YamlMappingNode ParseRootMapping(TextReader reader)
    {
        try
        {
            var yaml = new YamlStream();
            yaml.Load(reader);
            if (yaml.Documents.Count == 0 || yaml.Documents[0].RootNode is not YamlMappingNode mapping)
            {
                throw new FormatException("GEM model YAML root must be a non-empty mapping.");
            }

            return mapping;
        }
        catch (YamlException ex)
        {
            throw new FormatException($"Invalid GEM model YAML at line {ex.Start.Line}, column {ex.Start.Column}: {ex.Message}", ex);
        }
    }

    private static GemDialectOverride ParseDialect(YamlNode node)
    {
        YamlMappingNode map = RequireMapping(node, "dialect");
        return new GemDialectOverride
        {
            IdFormat = TryGetChild(map, "idFormat", out YamlNode idFmt)
                ? ParseEnum<GemIdFormat>(idFmt, "dialect.idFormat")
                : null,
            ClockFormat = TryGetChild(map, "clockFormat", out YamlNode clkFmt)
                ? ParseEnum<GemClockFormat>(clkFmt, "dialect.clockFormat")
                : null,
            S6F11RequireReply = TryGetChild(map, "s6F11RequireReply", out YamlNode s6f11)
                ? ParseBool(s6f11, "dialect.s6F11RequireReply")
                : null,
            ReportDefinitionPolicy = TryGetChild(map, "reportDefinitionPolicy", out YamlNode rptPol)
                ? ParseEnum<GemReportDefinitionPolicy>(rptPol, "dialect.reportDefinitionPolicy")
                : null,
            AutoInitiateS1F13 = TryGetChild(map, "autoInitiateS1F13", out YamlNode s1f13)
                ? ParseBool(s1f13, "dialect.autoInitiateS1F13")
                : null,
            EnableEnhancedRemoteCommands = TryGetChild(map, "enableEnhancedRemoteCommands", out YamlNode enhCmd)
                ? ParseBool(enhCmd, "dialect.enableEnhancedRemoteCommands")
                : null,
            EnableFormattedRecipes = TryGetChild(map, "enableFormattedRecipes", out YamlNode fmtRec)
                ? ParseBool(fmtRec, "dialect.enableFormattedRecipes")
                : null,
            StrictDeviceIdValidation = TryGetChild(map, "strictDeviceIdValidation", out YamlNode strictDev)
                ? ParseBool(strictDev, "dialect.strictDeviceIdValidation")
                : null,
            EnableGem300 = TryGetChild(map, "enableGem300", out YamlNode g300)
                ? ParseBool(g300, "dialect.enableGem300")
                : null,
            EnableFdcTrace = TryGetChild(map, "enableFdcTrace", out YamlNode fdc)
                ? ParseBool(fdc, "dialect.enableFdcTrace")
                : null,
            EnableLegacyMessages = TryGetChild(map, "enableLegacyMessages", out YamlNode legacy)
                ? ParseBool(legacy, "dialect.enableLegacyMessages")
                : null
        };
    }

    private static List<GemModelVariable> ParseVariables(YamlMappingNode root, string section)
    {
        if (!TryGetChild(root, section, out YamlNode node)) { return []; }
        YamlSequenceNode seq = RequireSequence(node, section);
        List<GemModelVariable> list = new(seq.Children.Count);
        for (int i = 0; i < seq.Children.Count; i++)
        {
            string ctx = $"{section}[{i}]";
            YamlMappingNode item = RequireMapping(seq.Children[i], ctx);
            GemId id = RequireGemId(item, $"{ctx}.id", "id");
            string name = RequireNonEmptyField(item, $"{ctx}.name", "name");
            SecsItemFormat fmt = TryGetChild(item, "format", out YamlNode fmtNode)
                ? ParseSecsItemFormat(fmtNode, $"{ctx}.format")
                : SecsItemFormat.Ascii;
            string units = TryGetChild(item, "units", out YamlNode unitsNode)
                ? RequireScalar(unitsNode, $"{ctx}.units")
                : string.Empty;
            SecsItem? def = TryGetChildAny(item, out YamlNode defNode, "default", "defaultValue")
                ? ParseSecsItem(defNode, fmt, $"{ctx}.default")
                : null;
            list.Add(new GemModelVariable(id, name, fmt, units, def));
        }

        return list;
    }

    private static List<GemModelEcid> ParseEcids(YamlMappingNode root)
    {
        if (!TryGetChild(root, "ecids", out YamlNode node)) { return []; }
        YamlSequenceNode seq = RequireSequence(node, "ecids");
        List<GemModelEcid> list = new(seq.Children.Count);
        for (int i = 0; i < seq.Children.Count; i++)
        {
            string ctx = $"ecids[{i}]";
            YamlMappingNode item = RequireMapping(seq.Children[i], ctx);
            GemId id = RequireGemId(item, $"{ctx}.id", "id");
            string name = RequireNonEmptyField(item, $"{ctx}.name", "name");
            SecsItemFormat fmt = TryGetChild(item, "format", out YamlNode fmtNode)
                ? ParseSecsItemFormat(fmtNode, $"{ctx}.format")
                : SecsItemFormat.U4;
            string units = TryGetChild(item, "units", out YamlNode unitsNode)
                ? RequireScalar(unitsNode, $"{ctx}.units")
                : string.Empty;
            SecsItem? def = TryGetChildAny(item, out YamlNode defNode, "default", "defaultValue")
                ? ParseSecsItem(defNode, fmt, $"{ctx}.default")
                : null;
            SecsItem? min = TryGetChildAny(item, out YamlNode minNode, "min", "minValue")
                ? ParseSecsItem(minNode, fmt, $"{ctx}.min")
                : null;
            SecsItem? max = TryGetChildAny(item, out YamlNode maxNode, "max", "maxValue")
                ? ParseSecsItem(maxNode, fmt, $"{ctx}.max")
                : null;
            list.Add(new GemModelEcid(id, name, fmt, units, def, min, max));
        }

        return list;
    }
}
