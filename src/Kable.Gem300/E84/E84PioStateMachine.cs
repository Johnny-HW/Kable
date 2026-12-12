namespace Kable.Gem300.E84;

using System;

/// <summary>
/// Pure SEMI E84 PIO state transition and passive-signal evaluation engine.
/// </summary>
internal sealed class E84PioStateMachine
{
    public E84HandshakeState State { get; private set; } = E84HandshakeState.Idle;
    public E84TransferType TransferType { get; private set; } = E84TransferType.None;
    public E84FaultCode FaultCode { get; private set; } = E84FaultCode.None;
    public string? FaultReason { get; private set; }
    public bool IsCarrierPresent { get; set; }
    public bool IsTransferAvailable { get; set; } = true;
    public bool IsSafetySafe { get; set; } = true;

    public E84PioStepResult EvaluateActiveSignals(E84ActiveSignals active, E84Options options)
    {
        if (State == E84HandshakeState.Faulted || !IsSafetySafe)
        {
            return default;
        }

        bool valid = active.HasFlag(E84ActiveSignals.Valid);
        bool csSelected = active.HasFlag(E84ActiveSignals.Cs0) || active.HasFlag(E84ActiveSignals.Cs1);
        bool trReq = active.HasFlag(E84ActiveSignals.TrReq);
        bool busy = active.HasFlag(E84ActiveSignals.Busy);
        bool compt = active.HasFlag(E84ActiveSignals.Compt);
        bool cont = active.HasFlag(E84ActiveSignals.Cont);

        return State switch
        {
            E84HandshakeState.Idle or E84HandshakeState.WaitNextTransfer
                => HandleIdleOrNext(valid, csSelected, cont, options),
            E84HandshakeState.WaitTrReq
                => valid
                    ? (trReq ? Transition(E84HandshakeState.WaitBusyOn, TransferType, options.TP2, E84FaultCode.TP2Timeout) : default)
                    : Fault(E84FaultCode.InvalidSignalSequence, "VALID dropped before TR_REQ."),
            E84HandshakeState.WaitBusyOn
                => valid
                    ? (busy ? Transition(E84HandshakeState.Transferring, TransferType, options.TP3, E84FaultCode.TP3Timeout) : default)
                    : Fault(E84FaultCode.InvalidSignalSequence, "VALID dropped before BUSY."),
            E84HandshakeState.Transferring
                => (!valid || !busy)
                    ? Fault(E84FaultCode.InvalidSignalSequence, "VALID or BUSY dropped before carrier presence changed.")
                    : default,
            E84HandshakeState.WaitBusyOff
                => valid
                    ? (!busy && !trReq && compt ? Transition(E84HandshakeState.WaitValidOff, TransferType, options.TP5, E84FaultCode.TP5Timeout) : default)
                    : Fault(E84FaultCode.InvalidSignalSequence, "VALID dropped before COMPT."),
            E84HandshakeState.WaitValidOff when !valid && !compt && !csSelected
                => CompleteTransfer(cont, options),
            _ => default
        };
    }

    public E84PioStepResult HandleCarrierPresenceChanged(bool present, E84Options options)
    {
        IsCarrierPresent = present;
        if (State == E84HandshakeState.Transferring &&
            ((TransferType == E84TransferType.Load && present) ||
             (TransferType == E84TransferType.Unload && !present)))
        {
            return Transition(E84HandshakeState.WaitBusyOff, TransferType, options.TP4, E84FaultCode.TP4Timeout);
        }

        return default;
    }

    public E84PioStepResult HandleTimerExpired(E84FaultCode timeoutCode, E84Options options)
    {
        if (State == E84HandshakeState.WaitDelayTd0)
        {
            return Transition(E84HandshakeState.WaitTrReq, TransferType, options.TP1, E84FaultCode.TP1Timeout);
        }

        if (State == E84HandshakeState.WaitDelayTd1)
        {
            return Transition(E84HandshakeState.Idle, E84TransferType.None, dueTime: null, E84FaultCode.None);
        }

        return timeoutCode != E84FaultCode.None
            ? Fault(timeoutCode, $"SEMI E84 {timeoutCode} expired in state {State}.")
            : default;
    }

    public E84PioStepResult TriggerEmergencyStop(string reason)
    {
        IsSafetySafe = false;
        return Fault(E84FaultCode.EmergencyStop, reason);
    }

    public E84StateChangedEventArgs? Reset()
    {
        IsSafetySafe = true;
        FaultCode = E84FaultCode.None;
        FaultReason = null;
        TransferType = E84TransferType.None;
        if (State == E84HandshakeState.Idle)
        {
            return null;
        }

        E84HandshakeState prev = State;
        State = E84HandshakeState.Idle;
        return new E84StateChangedEventArgs(prev, State, TransferType);
    }

    public E84PassiveSignals ComputePassiveSignals()
    {
        if (!IsSafetySafe || State == E84HandshakeState.Faulted)
        {
            return IsSafetySafe ? E84PassiveSignals.Es : E84PassiveSignals.None;
        }

        E84PassiveSignals signals = E84PassiveSignals.Es;
        if (IsTransferAvailable || State is not (E84HandshakeState.Idle or E84HandshakeState.WaitNextTransfer))
        {
            signals |= E84PassiveSignals.HoAvbl;
        }

        if (State is E84HandshakeState.WaitTrReq or E84HandshakeState.WaitBusyOn or E84HandshakeState.Transferring)
        {
            signals |= TransferType == E84TransferType.Load ? E84PassiveSignals.LReq : E84PassiveSignals.UReq;
        }

        if (State is E84HandshakeState.WaitBusyOn or E84HandshakeState.Transferring or E84HandshakeState.WaitBusyOff)
        {
            signals |= E84PassiveSignals.Ready;
        }

        return signals;
    }

    private E84PioStepResult HandleIdleOrNext(bool valid, bool csSelected, bool cont, E84Options options)
    {
        if (valid && csSelected)
        {
            if (!IsTransferAvailable)
            {
                return Fault(E84FaultCode.PortUnavailable, "Transfer requested while port unavailable.");
            }

            E84TransferType dir = IsCarrierPresent ? E84TransferType.Unload : E84TransferType.Load;
            return options.TD0 > TimeSpan.Zero
                ? Transition(E84HandshakeState.WaitDelayTd0, dir, options.TD0, E84FaultCode.None)
                : Transition(E84HandshakeState.WaitTrReq, dir, options.TP1, E84FaultCode.TP1Timeout);
        }

        if (State == E84HandshakeState.WaitNextTransfer && !cont)
        {
            return Transition(E84HandshakeState.Idle, E84TransferType.None, dueTime: null, E84FaultCode.None);
        }

        return default;
    }

    private E84PioStepResult CompleteTransfer(bool cont, E84Options options)
    {
        var completed = new E84TransferCompletedEventArgs(TransferType, cont);
        E84HandshakeState nextState = cont
            ? E84HandshakeState.WaitNextTransfer
            : (options.TD1 > TimeSpan.Zero ? E84HandshakeState.WaitDelayTd1 : E84HandshakeState.Idle);
        TimeSpan? nextDue = cont ? options.TP6 : (options.TD1 > TimeSpan.Zero ? options.TD1 : null);
        E84FaultCode nextTimeout = cont ? E84FaultCode.TP6Timeout : E84FaultCode.None;

        E84PioStepResult step = Transition(nextState, E84TransferType.None, nextDue, nextTimeout);
        return step with { Completed = completed };
    }

    private E84PioStepResult Transition(
        E84HandshakeState nextState,
        E84TransferType transferType,
        TimeSpan? dueTime,
        E84FaultCode timeoutCode)
    {
        E84HandshakeState prev = State;
        State = nextState;
        TransferType = transferType;
        E84StateChangedEventArgs? change = prev != nextState ? new E84StateChangedEventArgs(prev, nextState, transferType) : null;
        return new E84PioStepResult(Changed: true, UpdatePassive: true, change, Fault: null, Completed: null, dueTime, timeoutCode);
    }

    private E84PioStepResult Fault(E84FaultCode faultCode, string reason)
    {
        E84HandshakeState prev = State;
        State = E84HandshakeState.Faulted;
        FaultCode = faultCode;
        FaultReason = reason;
        TransferType = E84TransferType.None;
        E84StateChangedEventArgs? change = prev != E84HandshakeState.Faulted ? new E84StateChangedEventArgs(prev, State, TransferType) : null;
        return new E84PioStepResult(Changed: true, UpdatePassive: true, change, new E84FaultEventArgs(faultCode, reason), Completed: null, DueTime: null, E84FaultCode.None);
    }
}

internal readonly record struct E84PioStepResult(
    bool Changed,
    bool UpdatePassive,
    E84StateChangedEventArgs? StateChange,
    E84FaultEventArgs? Fault,
    E84TransferCompletedEventArgs? Completed,
    TimeSpan? DueTime,
    E84FaultCode TimeoutCode);
