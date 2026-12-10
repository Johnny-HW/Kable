namespace Kable.Gem.Models;

using System.Collections.Generic;
using Kable.Hsms.Secs2;

/// <summary>
/// Host command acknowledge codes (HCACK) for SEMI E5/E30 S2F42 and S2F50.
/// </summary>
public enum GemHcack : byte
{
    Acknowledge = 0,
    InvalidCommand = 1,
    CannotPerformNow = 2,
    InvalidParameter = 3,
    AcknowledgeAsync = 4,
    RejectedAlreadyInCondition = 5,
    NoSuchObject = 6
}

/// <summary>
/// Incoming host remote command request (S2F41 / S2F49).
/// </summary>
public sealed record GemRemoteCommandRequest(
    string Command,
    IReadOnlyDictionary<string, SecsItem> Parameters,
    string? ObjectSpecifier = null,
    string? ObjectType = null);

/// <summary>
/// Parameter-level validation failure returned in S2F42/S2F50 replies.
/// </summary>
public sealed record GemRemoteCommandParameterAck(string ParameterName, byte Cpack);

/// <summary>
/// Execution result returned by a remote command handler.
/// </summary>
public sealed record GemRemoteCommandResult(
    GemHcack Hcack,
    IReadOnlyList<GemRemoteCommandParameterAck>? ParameterErrors = null);
