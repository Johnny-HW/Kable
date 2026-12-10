namespace Kable.Generators.S7;

using Microsoft.CodeAnalysis;

internal static class S7DataBlockDiagnostics
{
    public static readonly DiagnosticDescriptor NonPartialType = new(
        id: "KABLES7001",
        title: "S7DataBlock type must be partial",
        messageFormat: "Type '{0}' annotated with [S7DataBlock] and all its containing types must be declared partial",
        category: "Kable.Generators.S7",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor InvalidOrOverlappingLayout = new(
        id: "KABLES7002",
        title: "Invalid or overlapping S7DataBlock field layout",
        messageFormat: "S7DataBlock '{0}': {1}",
        category: "Kable.Generators.S7",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor UnsupportedFieldType = new(
        id: "KABLES7003",
        title: "Unsupported S7Field member type",
        messageFormat: "Member '{0}' in S7DataBlock '{1}' has unsupported field type '{2}'",
        category: "Kable.Generators.S7",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);
}
