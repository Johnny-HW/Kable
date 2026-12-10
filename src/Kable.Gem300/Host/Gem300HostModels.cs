namespace Kable.Gem300.Host;

using System.Collections.Generic;
using Kable.Gem300.Abstractions;
using Kable.Gem300.E40;
using Kable.Hsms.Secs2;

/// <summary>
/// SEMI E39 status block decoded from Stream 14 replies.
/// </summary>
public sealed record Gem300E39Status(byte ObjAck, IReadOnlyList<Gem300Error> Errors)
{
    public bool Succeeded => ObjAck == 0 && Errors.Count == 0;
}

/// <summary>
/// Object ID and its decoded attributes returned by S14F2 or S14F4.
/// </summary>
public sealed record Gem300HostObjectAttributes(
    string ObjectId,
    IReadOnlyDictionary<string, SecsItem> Attributes);

/// <summary>
/// Result of S14F1 GetAttr or S14F3 SetAttr.
/// </summary>
public sealed record Gem300HostAttributeQueryResult(
    IReadOnlyList<Gem300HostObjectAttributes> Objects,
    Gem300E39Status Status);

/// <summary>
/// Result of S14F5 GetType.
/// </summary>
public sealed record Gem300HostObjectTypesResult(
    IReadOnlyList<string> ObjectTypes,
    Gem300E39Status Status);

/// <summary>
/// Attribute name list for an object type returned by S14F8.
/// </summary>
public sealed record Gem300HostTypeAttributes(
    string ObjectType,
    IReadOnlyList<string> AttributeNames);

/// <summary>
/// Result of S14F7 GetAttrName.
/// </summary>
public sealed record Gem300HostAttributeNamesResult(
    IReadOnlyList<Gem300HostTypeAttributes> Types,
    Gem300E39Status Status);

/// <summary>
/// Result of S14F9 CreateObject.
/// </summary>
public sealed record Gem300HostCreateObjectResult(
    string ObjectSpecifier,
    IReadOnlyDictionary<string, SecsItem> Attributes,
    Gem300E39Status Status);

/// <summary>
/// Result of S14F11 DeleteObject or S14F13 ObjectAction.
/// </summary>
public sealed record Gem300HostActionResult(
    IReadOnlyDictionary<string, SecsItem> Results,
    Gem300E39Status Status);

/// <summary>
/// Result of single-job Stream 16 transactions (S16F5, S16F11, S16F27).
/// </summary>
public sealed record Gem300HostJobAckResult(
    string JobId,
    bool Accepted,
    IReadOnlyList<Gem300Error> Errors)
{
    public bool Succeeded => Accepted && Errors.Count == 0;
}

/// <summary>
/// Result of multi-job Stream 16 transactions (S16F15, S16F17).
/// </summary>
public sealed record Gem300HostMultiJobAckResult(
    IReadOnlyList<string> JobIds,
    bool Accepted,
    IReadOnlyList<Gem300Error> Errors)
{
    public bool Succeeded => Accepted && Errors.Count == 0;
}

/// <summary>
/// Process Job summary entry returned by S16F19/S16F20.
/// </summary>
public sealed record Gem300HostProcessJobSummary(
    string ProcessJobId,
    E40ProcessJobState State);
