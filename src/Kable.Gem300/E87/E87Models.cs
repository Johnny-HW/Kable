namespace Kable.Gem300.E87;

using System;
using System.Collections.Generic;
using Kable.Gem300.Abstractions;
using Kable.Hsms.Secs2;

/// <summary>
/// Event payload describing an atomic transition in an E87 state machine dimension.
/// </summary>
public sealed class E87StateChangedEventArgs<TState> : EventArgs where TState : struct, Enum
{
    public E87StateChangedEventArgs(TState previousState, TState currentState, string? reason = null)
    {
        PreviousState = previousState;
        CurrentState = currentState;
        Reason = reason;
    }

    public TState PreviousState { get; }
    public TState CurrentState { get; }
    public string? Reason { get; }
}

/// <summary>
/// Decoded SEMI E87 S3F17 Carrier Action request.
/// </summary>
public sealed record E87CarrierActionRequest(
    uint DataId,
    string Action,
    string CarrierId,
    byte PortId,
    IReadOnlyDictionary<string, SecsItem> Parameters);

/// <summary>
/// Decoded SEMI E87 S3F25 Port Action request.
/// </summary>
public sealed record E87PortActionRequest(
    string Action,
    byte PortId,
    IReadOnlyDictionary<string, SecsItem> Parameters);

/// <summary>
/// Result of executing an E87 carrier or port action.
/// </summary>
public sealed record E87ActionResult(E87Caack Caack, IReadOnlyList<Gem300Error> Errors)
{
    public bool Succeeded => Caack == E87Caack.Ok && Errors.Count == 0;

    public static E87ActionResult Ok() => new(E87Caack.Ok, []);

    public static E87ActionResult Fail(E87Caack caack, uint errorCode, string errorText)
        => new(caack, [new Gem300Error(errorCode, errorText)]);
}
