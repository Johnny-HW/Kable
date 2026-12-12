namespace Kable.Eda.E125;

using System.Collections.Generic;

/// <summary>
/// Classification of an E125 equipment parameter projected from GEM or subsystem metadata.
/// </summary>
public enum E125ParameterKind
{
    StatusVariable = 0,
    DataVariable = 1,
    EquipmentConstant = 2,
    Metadata = 3
}

/// <summary>
/// SEMI E125 parameter definition exposed by an equipment module node.
/// </summary>
public sealed record E125ParameterDefinition(
    string Id,
    string Name,
    string DataType,
    E125ParameterKind Kind = E125ParameterKind.StatusVariable,
    string Units = "",
    string? DefaultValue = null,
    string? MinValue = null,
    string? MaxValue = null,
    string Description = "");

/// <summary>
/// SEMI E125 collection event definition referencing associated parameter identifiers.
/// </summary>
public sealed record E125EventDefinition(
    string Id,
    string Name,
    IReadOnlyList<string> ParameterIds,
    bool EnabledByDefault = true,
    string Description = "");

/// <summary>
/// SEMI E125 exception (alarm) definition exposed by an equipment module node.
/// </summary>
public sealed record E125ExceptionDefinition(
    string Id,
    string Name,
    int SeverityCode,
    string Message,
    string? SetEventId = null,
    string? ClearEventId = null,
    string Description = "");

/// <summary>
/// Hierarchical SEMI E125 module node describing an equipment root or subsystem (LoadPort, ProcessModule, etc.).
/// </summary>
public sealed record E125ModuleNode(
    string NodeId,
    string Name,
    string TypeName,
    IReadOnlyList<E125ParameterDefinition> Parameters,
    IReadOnlyList<E125EventDefinition> Events,
    IReadOnlyList<E125ExceptionDefinition> Exceptions,
    IReadOnlyList<E125ModuleNode> Children,
    IReadOnlyDictionary<string, string> Attributes);

/// <summary>
/// Root SEMI E125 Equipment Self Description model.
/// </summary>
public sealed record E125EquipmentModel(
    string EquipmentId,
    string ModelName,
    string SoftwareRevision,
    E125ModuleNode RootNode,
    string SchemaVersion = "SEMI-E125-0706",
    IReadOnlyDictionary<string, string>? Metadata = null);
