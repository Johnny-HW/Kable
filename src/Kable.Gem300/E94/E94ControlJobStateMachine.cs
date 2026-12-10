namespace Kable.Gem300.E94;

using System;

/// <summary>
/// Thread-safe SEMI E94 Control Job state machine enforcing valid lifecycle transitions.
/// </summary>
public sealed class E94ControlJobStateMachine
{
    private readonly object _sync = new();
    private E94ControlJobState _state;
    private E94CompletionOutcome _outcome = E94CompletionOutcome.None;

    public E94ControlJobStateMachine(
        string controlJobId,
        E94ControlJobState initialState = E94ControlJobState.Queued)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(controlJobId);
        ControlJobId = controlJobId;
        _state = initialState;
    }

    public string ControlJobId { get; }

    public E94ControlJobState State
    {
        get
        {
            lock (_sync)
            {
                return _state;
            }
        }
    }

    public E94CompletionOutcome Outcome
    {
        get
        {
            lock (_sync)
            {
                return _outcome;
            }
        }
    }

    public bool IsTerminal => State == E94ControlJobState.Completed;

    public bool CanDelete => State is E94ControlJobState.Queued or E94ControlJobState.Completed;

    public event EventHandler<E94StateChangedEventArgs>? StateChanged;

    public bool TrySelect(string? reason = null)
        => TryTransition(
            static s => s == E94ControlJobState.Queued,
            E94ControlJobState.Selected,
            E94CompletionOutcome.None,
            reason ?? nameof(TrySelect));

    public bool TryDeselect(string? reason = null)
        => TryTransition(
            static s => s is E94ControlJobState.Selected or E94ControlJobState.WaitingForStart,
            E94ControlJobState.Queued,
            E94CompletionOutcome.None,
            reason ?? nameof(TryDeselect));

    public bool TryMarkWaitingForStart(string? reason = null)
        => TryTransition(
            static s => s == E94ControlJobState.Selected,
            E94ControlJobState.WaitingForStart,
            E94CompletionOutcome.None,
            reason ?? nameof(TryMarkWaitingForStart));

    public bool TryStart(bool allowFromSelected = false, string? reason = null)
        => TryTransition(
            s => s == E94ControlJobState.WaitingForStart ||
                 (allowFromSelected && s == E94ControlJobState.Selected),
            E94ControlJobState.Executing,
            E94CompletionOutcome.None,
            reason ?? nameof(TryStart));

    public bool TryPause(string? reason = null)
        => TryTransition(
            static s => s == E94ControlJobState.Executing,
            E94ControlJobState.Paused,
            E94CompletionOutcome.None,
            reason ?? nameof(TryPause));

    public bool TryResume(string? reason = null)
        => TryTransition(
            static s => s == E94ControlJobState.Paused,
            E94ControlJobState.Executing,
            E94CompletionOutcome.None,
            reason ?? nameof(TryResume));

    public bool TryComplete(string? reason = null)
        => TryTransition(
            static s => s == E94ControlJobState.Executing,
            E94ControlJobState.Completed,
            E94CompletionOutcome.Completed,
            reason ?? nameof(TryComplete));

    public bool TryStop(string? reason = null)
        => TryTransition(
            static s => s != E94ControlJobState.Completed,
            E94ControlJobState.Completed,
            E94CompletionOutcome.Stopped,
            reason ?? nameof(TryStop));

    public bool TryAbort(string? reason = null)
        => TryTransition(
            static s => s != E94ControlJobState.Completed,
            E94ControlJobState.Completed,
            E94CompletionOutcome.Aborted,
            reason ?? nameof(TryAbort));

    public bool TryCancel(string? reason = null)
        => TryTransition(
            static s => s is E94ControlJobState.Queued
                or E94ControlJobState.Selected
                or E94ControlJobState.WaitingForStart,
            E94ControlJobState.Completed,
            E94CompletionOutcome.Cancelled,
            reason ?? nameof(TryCancel));

    private bool TryTransition(
        Func<E94ControlJobState, bool> predicate,
        E94ControlJobState nextState,
        E94CompletionOutcome nextOutcome,
        string reason)
    {
        E94StateChangedEventArgs? changed = null;
        lock (_sync)
        {
            if (!predicate(_state))
            {
                return false;
            }

            E94ControlJobState prev = _state;
            _state = nextState;
            if (nextState == E94ControlJobState.Completed)
            {
                _outcome = nextOutcome;
            }

            changed = new E94StateChangedEventArgs(prev, nextState, reason);
        }

        StateChanged?.Invoke(this, changed);
        return true;
    }
}
