namespace Kable.Gem300.E94;

using System;
using System.Collections.Generic;
using Kable.Gem300.Abstractions;

/// <summary>
/// Event payload describing an atomic transition in an <see cref="E94ControlJobStateMachine"/>.
/// </summary>
public sealed class E94StateChangedEventArgs : EventArgs
{
    public E94StateChangedEventArgs(
        E94ControlJobState previousState,
        E94ControlJobState currentState,
        string? reason = null)
    {
        PreviousState = previousState;
        CurrentState = currentState;
        Reason = reason;
    }

    public E94ControlJobState PreviousState { get; }
    public E94ControlJobState CurrentState { get; }
    public string? Reason { get; }
}

/// <summary>
/// Specification used to create an <see cref="E94ControlJob"/>.
/// </summary>
public sealed record E94ControlJobCreateRequest(
    string ControlJobId,
    IReadOnlyList<string> CarrierInputSpec,
    IReadOnlyList<string> ProcessJobIds,
    E94StartMethod StartMethod = E94StartMethod.HostStart,
    string DataCollectionPlan = "",
    IReadOnlyList<string>? MaterialOutSpec = null,
    IReadOnlyList<string>? PauseEvents = null);

/// <summary>
/// Result of executing a Control Job creation or lifecycle command.
/// </summary>
public sealed record E94ActionResult(bool Accepted, IReadOnlyList<Gem300Error> Errors)
{
    public bool Succeeded => Accepted && Errors.Count == 0;

    public static E94ActionResult Ok() => new(true, []);

    public static E94ActionResult Fail(uint errorCode, string errorText)
        => new(false, [new Gem300Error(errorCode, errorText)]);
}
