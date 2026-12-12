namespace Kable.Gem300.E84;

using System;

/// <summary>
/// SEMI E84 Active (AMHS / OHT vehicle to equipment) PIO signals.
/// </summary>
[Flags]
public enum E84ActiveSignals : byte
{
    None = 0,
    Valid = 1 << 0,
    Cs0 = 1 << 1,
    Cs1 = 1 << 2,
    TrReq = 1 << 3,
    Busy = 1 << 4,
    Compt = 1 << 5,
    Cont = 1 << 6
}

/// <summary>
/// SEMI E84 Passive (equipment / LoadPort to AMHS / OHT vehicle) PIO signals.
/// </summary>
[Flags]
public enum E84PassiveSignals : byte
{
    None = 0,
    LReq = 1 << 0,
    UReq = 1 << 1,
    Ready = 1 << 2,
    HoAvbl = 1 << 3,
    Es = 1 << 4
}

/// <summary>
/// Direction of a SEMI E84 PIO handoff cycle.
/// </summary>
public enum E84TransferType
{
    None = 0,
    Load = 1,
    Unload = 2
}

/// <summary>
/// Execution state of the SEMI E84 PIO handshake state machine.
/// </summary>
public enum E84HandshakeState
{
    Idle = 0,
    WaitDelayTd0 = 1,
    WaitTrReq = 2,
    WaitBusyOn = 3,
    Transferring = 4,
    WaitBusyOff = 5,
    WaitValidOff = 6,
    WaitNextTransfer = 7,
    WaitDelayTd1 = 8,
    Faulted = 9
}

/// <summary>
/// Fault classification for SEMI E84 PIO timeouts and interlock trips.
/// </summary>
public enum E84FaultCode
{
    None = 0,
    TP1Timeout = 1,
    TP2Timeout = 2,
    TP3Timeout = 3,
    TP4Timeout = 4,
    TP5Timeout = 5,
    TP6Timeout = 6,
    EmergencyStop = 7,
    InvalidSignalSequence = 8,
    PortUnavailable = 9
}

public sealed class E84ActiveSignalsChangedEventArgs(E84ActiveSignals previous, E84ActiveSignals current) : EventArgs
{
    public E84ActiveSignals Previous { get; } = previous;
    public E84ActiveSignals Current { get; } = current;
}

public sealed class E84PassiveSignalsChangedEventArgs(E84PassiveSignals previous, E84PassiveSignals current) : EventArgs
{
    public E84PassiveSignals Previous { get; } = previous;
    public E84PassiveSignals Current { get; } = current;
}

public sealed class E84StateChangedEventArgs(
    E84HandshakeState previousState,
    E84HandshakeState currentState,
    E84TransferType transferType) : EventArgs
{
    public E84HandshakeState PreviousState { get; } = previousState;
    public E84HandshakeState CurrentState { get; } = currentState;
    public E84TransferType TransferType { get; } = transferType;
}

public sealed class E84FaultEventArgs(E84FaultCode faultCode, string reason) : EventArgs
{
    public E84FaultCode FaultCode { get; } = faultCode;
    public string Reason { get; } = reason;
}

public sealed class E84TransferCompletedEventArgs(E84TransferType transferType, bool continuousHandoff) : EventArgs
{
    public E84TransferType TransferType { get; } = transferType;
    public bool ContinuousHandoff { get; } = continuousHandoff;
}
