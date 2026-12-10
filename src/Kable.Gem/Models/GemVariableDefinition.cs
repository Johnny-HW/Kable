namespace Kable.Gem.Models;

using Kable.Hsms.Secs2;

/// <summary>
/// Classification of SEMI E30 variables.
/// </summary>
public enum GemVariableKind
{
    Svid = 0,
    Dvid = 1,
    Ecid = 2
}

/// <summary>
/// Metadata definition for a GEM Status Variable (SVID), Data Variable (DVID), or Equipment Constant (ECID).
/// </summary>
public sealed record GemVariableDefinition(
    GemId Id,
    string Name,
    SecsItemFormat Format,
    string Units = "",
    GemVariableKind Kind = GemVariableKind.Svid,
    SecsItem? DefaultValue = null,
    SecsItem? MinValue = null,
    SecsItem? MaxValue = null);
