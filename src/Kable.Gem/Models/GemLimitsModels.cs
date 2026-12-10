namespace Kable.Gem.Models;

using Kable.Hsms.Secs2;

/// <summary>
/// Monitoring zones for SEMI E30 variable limit checking (S2F45-S2F48).
/// </summary>
public enum GemLimitZone : byte
{
    Undefined = 0,
    InLimits = 1,
    AboveUpper = 2,
    BelowLower = 3
}

/// <summary>
/// Limit threshold definition bound to a variable ID and limit identifier.
/// </summary>
public sealed record GemLimitDefinition(
    GemId VariableId,
    byte LimitId,
    SecsItem? UpperDeadband,
    SecsItem? LowerDeadband,
    bool Enabled = true);

/// <summary>
/// Notification payload emitted when a monitored variable crosses a limit deadband.
/// </summary>
public sealed record GemLimitTransition(
    GemId VariableId,
    byte LimitId,
    GemLimitZone PreviousZone,
    GemLimitZone CurrentZone,
    SecsItem CurrentValue);
