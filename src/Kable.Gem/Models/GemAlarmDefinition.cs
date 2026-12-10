namespace Kable.Gem.Models;

/// <summary>
/// Metadata definition for a SEMI E30 alarm (S5F1/S5F3/S5F5).
/// </summary>
public sealed record GemAlarmDefinition(
    GemId Id,
    string Text,
    byte Code = 0,
    GemId? SetEventId = null,
    GemId? ClearEventId = null);
