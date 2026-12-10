namespace Kable.Generators.Localization;

using Microsoft.CodeAnalysis;

internal static class LocalizationDiagnostics
{
    public static readonly DiagnosticDescriptor ParseFailed = new(
        id: "KABLELOC001",
        title: "Translation YAML could not be parsed",
        messageFormat: "Failed to parse translation YAML '{0}': {1}",
        category: "Kable.Generators.Localization",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor InvalidEntry = new(
        id: "KABLELOC002",
        title: "Invalid translation YAML entry",
        messageFormat: "Translation YAML '{0}' has an invalid entry: {1}",
        category: "Kable.Generators.Localization",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static Diagnostic Parse(string path, string message) =>
        Diagnostic.Create(ParseFailed, Location.None, path, message);

    public static Diagnostic Invalid(string path, string message) =>
        Diagnostic.Create(InvalidEntry, Location.None, path, message);
}
