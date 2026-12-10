namespace Kable.Gem300.E40;

using System;

/// <summary>
/// Thread-safe SEMI E40 Process Job state machine enforcing valid lifecycle transitions.
/// </summary>
public sealed class E40ProcessJobStateMachine
{
    private readonly object _sync = new();
    private E40ProcessJobState _state;

    public E40ProcessJobStateMachine(
        string processJobId,
        E40ProcessJobState initialState = E40ProcessJobState.Queued)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(processJobId);
        ProcessJobId = processJobId;
        _state = initialState;
    }

    public string ProcessJobId { get; }

    public E40ProcessJobState State
    {
        get
        {
            lock (_sync)
            {
                return _state;
            }
        }
    }

    public bool IsTerminal => State == E40ProcessJobState.Complete;

    public bool CanDequeue => State is E40ProcessJobState.Queued
        or E40ProcessJobState.WaitingForStart
        or E40ProcessJobState.Complete;

    public event EventHandler<E40StateChangedEventArgs>? StateChanged;

    public bool TryBeginSetup(string? reason = null)
        => TryTransition(
            static s => s == E40ProcessJobState.Queued,
            E40ProcessJobState.SettingUp,
            reason ?? nameof(TryBeginSetup));

    public bool TryCompleteSetup(bool startImmediately = false, string? reason = null)
        => TryTransition(
            static s => s == E40ProcessJobState.SettingUp,
            startImmediately ? E40ProcessJobState.Processing : E40ProcessJobState.WaitingForStart,
            reason ?? nameof(TryCompleteSetup));

    public bool TryStart(bool allowFromSettingUp = false, string? reason = null)
        => TryTransition(
            s => s == E40ProcessJobState.WaitingForStart ||
                 (allowFromSettingUp && s == E40ProcessJobState.SettingUp),
            E40ProcessJobState.Processing,
            reason ?? nameof(TryStart));

    public bool TryPause(string? reason = null)
        => TryTransition(
            static s => s is E40ProcessJobState.SettingUp
                or E40ProcessJobState.WaitingForStart
                or E40ProcessJobState.Processing,
            E40ProcessJobState.Pausing,
            reason ?? nameof(TryPause));

    public bool TryCompletePause(string? reason = null)
        => TryTransition(
            static s => s == E40ProcessJobState.Pausing,
            E40ProcessJobState.Paused,
            reason ?? nameof(TryCompletePause));

    public bool TryResume(string? reason = null)
        => TryTransition(
            static s => s == E40ProcessJobState.Paused,
            E40ProcessJobState.Processing,
            reason ?? nameof(TryResume));

    public bool TryCompleteProcess(string? reason = null)
        => TryTransition(
            static s => s == E40ProcessJobState.Processing,
            E40ProcessJobState.ProcessComplete,
            reason ?? nameof(TryCompleteProcess));

    public bool TryStop(string? reason = null)
        => TryTransition(
            static s => s is E40ProcessJobState.Queued
                or E40ProcessJobState.SettingUp
                or E40ProcessJobState.WaitingForStart
                or E40ProcessJobState.Processing
                or E40ProcessJobState.Pausing
                or E40ProcessJobState.Paused
                or E40ProcessJobState.ProcessComplete,
            E40ProcessJobState.Stopping,
            reason ?? nameof(TryStop));

    public bool TryAbort(string? reason = null)
        => TryTransition(
            static s => s is not (E40ProcessJobState.Aborting or E40ProcessJobState.Complete),
            E40ProcessJobState.Aborting,
            reason ?? nameof(TryAbort));

    public bool TryComplete(string? reason = null)
        => TryTransition(
            static s => s is E40ProcessJobState.ProcessComplete
                or E40ProcessJobState.Stopping
                or E40ProcessJobState.Aborting,
            E40ProcessJobState.Complete,
            reason ?? nameof(TryComplete));

    public bool TryCancel(string? reason = null)
        => TryTransition(
            static s => s is E40ProcessJobState.Queued
                or E40ProcessJobState.SettingUp
                or E40ProcessJobState.WaitingForStart,
            E40ProcessJobState.Complete,
            reason ?? nameof(TryCancel));

    private bool TryTransition(
        Func<E40ProcessJobState, bool> predicate,
        E40ProcessJobState nextState,
        string reason)
    {
        E40StateChangedEventArgs? changed = null;
        lock (_sync)
        {
            if (!predicate(_state))
            {
                return false;
            }

            E40ProcessJobState prev = _state;
            _state = nextState;
            changed = new E40StateChangedEventArgs(prev, nextState, reason);
        }

        StateChanged?.Invoke(this, changed);
        return true;
    }
}
