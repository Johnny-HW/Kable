namespace Kable.Gem300.E40;

using System;
using System.Collections.Generic;
using Kable.Gem300.Abstractions;
using Kable.Hsms.Secs2;

/// <summary>
/// Event payload describing an atomic transition in an <see cref="E40ProcessJobStateMachine"/>.
/// </summary>
public sealed class E40StateChangedEventArgs : EventArgs
{
    public E40StateChangedEventArgs(
        E40ProcessJobState previousState,
        E40ProcessJobState currentState,
        string? reason = null)
    {
        PreviousState = previousState;
        CurrentState = currentState;
        Reason = reason;
    }

    public E40ProcessJobState PreviousState { get; }
    public E40ProcessJobState CurrentState { get; }
    public string? Reason { get; }
}

/// <summary>
/// Material target entry (carrier with slot selection or individual substrate ID) for an E40 Process Job.
/// </summary>
public sealed record E40MaterialSpec(
    string CarrierId,
    IReadOnlyList<byte> Slots,
    string? SubstrateId = null);

/// <summary>
/// Recipe selection and variable tuning specification for an E40 Process Job.
/// </summary>
public sealed record E40RecipeSpec(
    E40RecipeMethod Method,
    string RecipeId,
    IReadOnlyDictionary<string, SecsItem> Parameters);

/// <summary>
/// Decoded SEMI E40 S16F11 / S16F15 Process Job creation definition.
/// </summary>
public sealed record E40ProcessJobCreateRequest(
    uint DataId,
    string ProcessJobId,
    E40MaterialFormat MaterialFormat,
    IReadOnlyList<E40MaterialSpec> Materials,
    E40RecipeSpec Recipe,
    bool ProcessStart,
    IReadOnlyList<string> PauseEvents);

/// <summary>
/// Decoded SEMI E40 S16F5 Process Job command request.
/// </summary>
public sealed record E40ProcessJobCommandRequest(
    uint DataId,
    string ProcessJobId,
    E40ProcessJobCommand Command,
    IReadOnlyDictionary<string, SecsItem> Parameters);

/// <summary>
/// Decoded SEMI E40/E94 S16F27 Control Job or Process Job command request.
/// </summary>
public sealed record E40ControlCommandRequest(
    uint DataId,
    string JobId,
    string Command,
    IReadOnlyDictionary<string, SecsItem> Parameters);

/// <summary>
/// Result of executing an E40 job operation or command.
/// </summary>
public sealed record E40ActionResult(bool Accepted, IReadOnlyList<Gem300Error> Errors)
{
    public bool Succeeded => Accepted && Errors.Count == 0;

    public static E40ActionResult Ok() => new(true, []);

    public static E40ActionResult Fail(uint errorCode, string errorText)
        => new(false, [new Gem300Error(errorCode, errorText)]);
}
