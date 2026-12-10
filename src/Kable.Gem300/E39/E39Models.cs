namespace Kable.Gem300.E39;

using System;
using System.Collections.Generic;
using Kable.Gem300.Abstractions;
using Kable.Hsms.Secs2;

/// <summary>
/// Access policy for a SEMI E39 managed object attribute.
/// </summary>
public enum E39AttributeAccess
{
    ReadOnly = 0,
    ReadWrite = 1
}

/// <summary>
/// SEMI E39 S14F1 attribute filter relation codes.
/// </summary>
public enum E39FilterRelation
{
    Equal = 0,
    NotEqual = 1,
    LessThan = 2,
    LessThanOrEqual = 3,
    GreaterThan = 4,
    GreaterThanOrEqual = 5,
    Present = 6
}

/// <summary>
/// Metadata definition for an E39 object attribute.
/// </summary>
public sealed record E39AttributeDefinition(
    string Name,
    E39AttributeAccess Access = E39AttributeAccess.ReadOnly,
    SecsItem? DefaultValue = null,
    Func<SecsItem, bool>? Validator = null);

/// <summary>
/// Schema and lifecycle factory definition for a SEMI E39 object type.
/// </summary>
public sealed record E39ObjectTypeDefinition(
    string ObjectType,
    IReadOnlyList<E39AttributeDefinition> Attributes,
    bool CanHostCreate = false,
    bool CanHostDelete = false,
    Func<string, IReadOnlyDictionary<string, SecsItem>, E39ObjectRecord>? Factory = null,
    Func<E39ObjectRecord, IReadOnlyDictionary<string, SecsItem>, Gem300Error?>? DeleteValidator = null);

/// <summary>
/// Attribute filter predicate parsed from S14F1 GetAttr requests.
/// </summary>
public sealed record E39AttributeFilter(
    string AttributeName,
    SecsItem Value,
    E39FilterRelation Relation);

/// <summary>
/// Request context dispatched to registered E39 S14F13 (attached) or S14F15 (supervised) action handlers.
/// </summary>
public sealed record E39ActionRequest(
    string ObjectType,
    string ObjectId,
    string ObjectSpecifier,
    string Command,
    IReadOnlyDictionary<string, SecsItem> Parameters,
    bool IsSupervised);

/// <summary>
/// Result returned by an E39 object action handler.
/// </summary>
public sealed record E39ActionResult(
    IReadOnlyList<KeyValuePair<string, SecsItem>> Results,
    IReadOnlyList<Gem300Error> Errors)
{
    public bool Succeeded => Errors.Count == 0;

    public static E39ActionResult Ok(params KeyValuePair<string, SecsItem>[] results)
        => new(results, []);

    public static E39ActionResult Fail(uint errorCode, string errorText)
        => new([], [new Gem300Error(errorCode, errorText)]);
}
