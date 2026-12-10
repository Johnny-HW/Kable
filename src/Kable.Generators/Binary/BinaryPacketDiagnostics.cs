namespace Kable.Generators.Binary;

using Microsoft.CodeAnalysis;

internal static class BinaryPacketDiagnostics
{
    public static readonly DiagnosticDescriptor NonPartialOrNonStruct = new(
        id: "KABLEBIN001",
        title: "BinaryPacket type must be a partial struct",
        messageFormat: "Type '{0}' annotated with [BinaryPacket] and all its enclosing types must be partial structs",
        category: "Kable.Generators.Binary",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor InvalidOrOverlappingOffset = new(
        id: "KABLEBIN002",
        title: "WireField offset is invalid or overlaps another field",
        messageFormat: "Type '{0}': {1}",
        category: "Kable.Generators.Binary",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor UnsupportedFieldType = new(
        id: "KABLEBIN003",
        title: "WireField member type is not supported",
        messageFormat: "Member '{0}' on '{1}' has unsupported type '{2}'. Supported types: byte, sbyte, ushort, short, uint, int, ulong, long.",
        category: "Kable.Generators.Binary",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor InvalidPacketSize = new(
        id: "KABLEBIN004",
        title: "BinaryPacket Size is invalid or smaller than field layout",
        messageFormat: "Type '{0}': {1}",
        category: "Kable.Generators.Binary",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor InvalidUsageOrUnconstructible = new(
        id: "KABLEBIN005",
        title: "BinaryPacket or WireField usage is invalid",
        messageFormat: "Type '{0}': {1}",
        category: "Kable.Generators.Binary",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);
}
