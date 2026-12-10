namespace Kable.Gem300.Tracking;

using System;

/// <summary>
/// Immutable snapshot of a SEMI E116 EPT module state.
/// </summary>
public sealed record E116EptSnapshot(
    string ModuleId,
    E116EptState State,
    E116EptState PreviousState,
    string BlockedReason,
    string TaskName,
    E116TaskType TaskType,
    DateTimeOffset StateEnteredAtUtc);

/// <summary>
/// Event payload emitted on SEMI E116 EPT state transitions.
/// </summary>
public sealed class E116EptChangedEventArgs : EventArgs
{
    public E116EptChangedEventArgs(E116EptSnapshot snapshot)
    {
        Snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
    }

    public E116EptSnapshot Snapshot { get; }
}

/// <summary>
/// Immutable snapshot of a SEMI E157 Module Process Tracking (MPT) chamber state and active recipe step.
/// </summary>
public sealed record E157ModuleProcessSnapshot(
    string ChamberId,
    E157ModuleProcessState State,
    E157ModuleProcessState PreviousState,
    string RecipeId,
    string StepId,
    string StepName,
    uint RecipeStepNumber,
    bool IsStepActive,
    DateTimeOffset StateEnteredAtUtc);

/// <summary>
/// Event payload emitted on SEMI E157 MPT module state transitions.
/// </summary>
public sealed class E157ModuleStateChangedEventArgs : EventArgs
{
    public E157ModuleStateChangedEventArgs(E157ModuleProcessSnapshot snapshot)
    {
        Snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
    }

    public E157ModuleProcessSnapshot Snapshot { get; }
}
