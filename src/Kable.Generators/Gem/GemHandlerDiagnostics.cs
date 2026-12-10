namespace Kable.Generators.Gem;

using Microsoft.CodeAnalysis;

internal static class GemHandlerDiagnostics
{
    public static readonly DiagnosticDescriptor NonPartialType = new(
        id: "KABLEGEM001",
        title: "GemHandler containing type must be partial",
        messageFormat: "Type '{0}' containing [GemHandler] methods and all its enclosing types must be non-static partial classes",
        category: "Kable.Generators.Gem",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor UnsupportedSignature = new(
        id: "KABLEGEM002",
        title: "Unsupported GemHandler method signature or attribute",
        messageFormat: "Method '{0}' in '{1}': {2}",
        category: "Kable.Generators.Gem",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor DuplicateStreamFunction = new(
        id: "KABLEGEM003",
        title: "Duplicate GemHandler stream and function",
        messageFormat: "Duplicate [GemHandler({0}, {1})] on type '{2}'",
        category: "Kable.Generators.Gem",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor InvalidGuardProperty = new(
        id: "KABLEGEM004",
        title: "Invalid GemHandler GuardProperty",
        messageFormat: "GuardProperty '{0}' on '{1}' must reference an accessible readable bool property or field on '{2}'",
        category: "Kable.Generators.Gem",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);
}
