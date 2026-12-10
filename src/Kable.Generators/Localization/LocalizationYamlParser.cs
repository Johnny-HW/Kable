namespace Kable.Generators.Localization;

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

internal static class LocalizationYamlParser
{
    public static bool TryParse(
        SourceProductionContext context,
        LocalizationFileInput file,
        ImmutableHashSet<string>? validErrorCodes,
        out ImmutableArray<LanguageTranslations> languages)
    {
        languages = ImmutableArray<LanguageTranslations>.Empty;
        if (string.IsNullOrWhiteSpace(file.Text))
        {
            context.ReportDiagnostic(LocalizationDiagnostics.Invalid(file.Path, "Translation file is empty."));
            return false;
        }

        YamlMappingNode root;
        try
        {
            using var reader = new StringReader(file.Text);
            var yaml = new YamlStream();
            yaml.Load(reader);
            if (yaml.Documents.Count == 0 || yaml.Documents[0].RootNode is not YamlMappingNode mapping)
            {
                context.ReportDiagnostic(LocalizationDiagnostics.Invalid(file.Path, "Root node must be a YAML mapping."));
                return false;
            }

            root = mapping;
        }
        catch (Exception ex) when (ex is YamlException or ArgumentException)
        {
            context.ReportDiagnostic(LocalizationDiagnostics.Parse(file.Path, ex.Message));
            return false;
        }

        var languagesNode = TryGetChild(root, "languages") as YamlMappingNode;
        if (languagesNode is null)
        {
            context.ReportDiagnostic(LocalizationDiagnostics.Invalid(file.Path, "Missing required 'languages' mapping."));
            return false;
        }

        var result = ImmutableArray.CreateBuilder<LanguageTranslations>();
        var seenCultures = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var langPair in languagesNode.Children)
        {
            if (langPair.Key is not YamlScalarNode langKeyNode || string.IsNullOrWhiteSpace(langKeyNode.Value))
            {
                context.ReportDiagnostic(LocalizationDiagnostics.Invalid(file.Path, "Language key must be a non-empty string."));
                return false;
            }

            string cultureCode = langKeyNode.Value!.Trim();
            if (!seenCultures.Add(cultureCode))
            {
                context.ReportDiagnostic(LocalizationDiagnostics.Invalid(file.Path, $"Duplicate language section '{cultureCode}'."));
                return false;
            }

            if (langPair.Value is not YamlMappingNode langSection)
            {
                context.ReportDiagnostic(LocalizationDiagnostics.Invalid(file.Path, $"Language '{cultureCode}' must map to an object."));
                return false;
            }

            if (!TryReadSection(context, file.Path, cultureCode, langSection, validErrorCodes, out var parsed))
            {
                return false;
            }

            result.Add(parsed!);
        }

        languages = result.ToImmutable();
        return true;
    }

    private static bool TryReadSection(
        SourceProductionContext context,
        string path,
        string cultureCode,
        YamlMappingNode langSection,
        ImmutableHashSet<string>? validErrorCodes,
        out LanguageTranslations? parsed)
    {
        parsed = null;
        var errors = ImmutableArray.CreateBuilder<TranslationEntry>();
        var strings = ImmutableArray.CreateBuilder<TranslationEntry>();

        if (TryGetChild(langSection, "errors") is { } errorsNode)
        {
            if (errorsNode is not YamlMappingNode errMap ||
                !TryReadEntries(context, path, cultureCode, "errors", errMap, validErrorCodes, errors))
            {
                if (errorsNode is not YamlMappingNode)
                {
                    context.ReportDiagnostic(LocalizationDiagnostics.Invalid(path, $"Language '{cultureCode}' 'errors' must be a mapping."));
                }

                return false;
            }
        }

        if (TryGetChild(langSection, "strings") is { } stringsNode)
        {
            if (stringsNode is not YamlMappingNode strMap ||
                !TryReadEntries(context, path, cultureCode, "strings", strMap, validErrorCodes: null, strings))
            {
                if (stringsNode is not YamlMappingNode)
                {
                    context.ReportDiagnostic(LocalizationDiagnostics.Invalid(path, $"Language '{cultureCode}' 'strings' must be a mapping."));
                }

                return false;
            }
        }

        parsed = new LanguageTranslations(cultureCode, errors.ToImmutable(), strings.ToImmutable());
        return true;
    }

    private static bool TryReadEntries(
        SourceProductionContext context,
        string path,
        string cultureCode,
        string sectionName,
        YamlMappingNode map,
        ImmutableHashSet<string>? validErrorCodes,
        ImmutableArray<TranslationEntry>.Builder target)
    {
        bool isErrorSection = string.Equals(sectionName, "errors", StringComparison.Ordinal);
        var seenKeys = new HashSet<string>(isErrorSection ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);

        foreach (var pair in map.Children)
        {
            if (pair.Key is not YamlScalarNode keyNode || string.IsNullOrWhiteSpace(keyNode.Value))
            {
                context.ReportDiagnostic(LocalizationDiagnostics.Invalid(path, $"Empty key in '{cultureCode}.{sectionName}'."));
                return false;
            }

            string key = keyNode.Value!;
            if (!seenKeys.Add(key))
            {
                context.ReportDiagnostic(LocalizationDiagnostics.Invalid(path, $"Duplicate key '{key}' in '{cultureCode}.{sectionName}'."));
                return false;
            }

            if (isErrorSection)
            {
                if (!SyntaxFacts.IsValidIdentifier(key))
                {
                    context.ReportDiagnostic(LocalizationDiagnostics.Invalid(path, $"Invalid KableErrorCode identifier '{key}' in '{cultureCode}.errors'."));
                    return false;
                }

                if (validErrorCodes is not null && !validErrorCodes.Contains(key))
                {
                    context.ReportDiagnostic(LocalizationDiagnostics.Invalid(path, $"Unknown KableErrorCode '{key}' in '{cultureCode}.errors'."));
                    return false;
                }
            }

            if (pair.Value is not YamlScalarNode valNode || valNode.Value is null)
            {
                context.ReportDiagnostic(LocalizationDiagnostics.Invalid(
                    path,
                    $"Key '{key}' in '{cultureCode}.{sectionName}' must have a scalar string value."));
                return false;
            }

            target.Add(new TranslationEntry(key, valNode.Value));
        }

        return true;
    }

    private static YamlNode? TryGetChild(YamlMappingNode node, string key)
    {
        foreach (var pair in node.Children)
        {
            if (pair.Key is YamlScalarNode scalar && string.Equals(scalar.Value, key, StringComparison.Ordinal))
            {
                return pair.Value;
            }
        }

        return null;
    }
}
