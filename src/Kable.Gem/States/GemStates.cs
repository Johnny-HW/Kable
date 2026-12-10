namespace Kable.Gem.States;

using System;

/// <summary>
/// SEMI E30 communication state model.
/// </summary>
public enum GemCommState
{
    Disabled = 0,
    WaitCrFromHost = 1,
    WaitDelay = 2,
    WaitCra = 3,
    Communicating = 4
}

/// <summary>
/// SEMI E30 control state model.
/// </summary>
public enum GemControlState
{
    EquipmentOffline = 0,
    AttemptOnline = 1,
    HostOffline = 2,
    OnlineLocal = 3,
    OnlineRemote = 4
}

/// <summary>
/// SEMI E30 spooling state model.
/// </summary>
public enum GemSpoolState
{
    Inactive = 0,
    Active = 1,
    Purge = 2,
    Transmit = 3
}

/// <summary>
/// Standard SEMI E30 equipment processing states.
/// </summary>
public enum GemProcessState
{
    Init = 0,
    Idle = 1,
    Setup = 2,
    Ready = 3,
    Executing = 4,
    Pause = 5,
    Error = 6
}

/// <summary>
/// Event payload describing an atomic transition in a GEM state machine dimension.
/// </summary>
public sealed class GemStateChangedEventArgs<TState> : EventArgs where TState : struct, Enum
{
    public GemStateChangedEventArgs(TState previousState, TState currentState, string? reason = null)
    {
        PreviousState = previousState;
        CurrentState = currentState;
        Reason = reason;
    }

    public TState PreviousState { get; }
    public TState CurrentState { get; }
    public string? Reason { get; }
}
