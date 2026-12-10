namespace Kable.Gem300.E87;

using System;

/// <summary>
/// Thread-safe SEMI E87 Load Port state machine managing TransferState, AccessMode, ReservationState, and AssociationState.
/// </summary>
public sealed class E87LoadPortStateMachine
{
    private readonly object _sync = new();
    private E87TransferState _transferState = E87TransferState.ReadyToLoad;
    private E87AccessMode _accessMode = E87AccessMode.Auto;
    private E87ReservationState _reservationState = E87ReservationState.NotReserved;
    private E87AssociationState _associationState = E87AssociationState.NotAssociated;
    private string? _associatedCarrierId;

    public E87LoadPortStateMachine(byte portId, string? portName = null, E87TransferState initialState = E87TransferState.ReadyToLoad)
    {
        if (portId == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(portId), "Port ID must be >= 1.");
        }

        PortId = portId;
        PortName = string.IsNullOrWhiteSpace(portName) ? $"LP{portId}" : portName;
        _transferState = initialState;
    }

    public byte PortId { get; }
    public string PortName { get; }

    public E87TransferState TransferState { get { lock (_sync) return _transferState; } }
    public E87AccessMode AccessMode { get { lock (_sync) return _accessMode; } }
    public E87ReservationState ReservationState { get { lock (_sync) return _reservationState; } }
    public E87AssociationState AssociationState { get { lock (_sync) return _associationState; } }
    public string? AssociatedCarrierId { get { lock (_sync) return _associatedCarrierId; } }
    public bool IsInService { get { lock (_sync) return _transferState != E87TransferState.OutOfService; } }

    public event EventHandler<E87StateChangedEventArgs<E87TransferState>>? TransferStateChanged;
    public event EventHandler<E87StateChangedEventArgs<E87AccessMode>>? AccessModeChanged;
    public event EventHandler<E87StateChangedEventArgs<E87ReservationState>>? ReservationStateChanged;
    public event EventHandler<E87StateChangedEventArgs<E87AssociationState>>? AssociationStateChanged;

    public bool TrySetInService(bool hasCarrier = false, string? reason = null)
    {
        E87StateChangedEventArgs<E87TransferState>? change = null;
        lock (_sync)
        {
            if (_transferState != E87TransferState.OutOfService)
            {
                return false;
            }

            E87TransferState next = hasCarrier ? E87TransferState.TransferBlocked : E87TransferState.ReadyToLoad;
            change = SetTransferLocked(next, reason ?? nameof(TrySetInService));
        }

        return Raise(TransferStateChanged, change);
    }

    public bool TrySetOutOfService(string? reason = null)
    {
        E87StateChangedEventArgs<E87TransferState>? change = null;
        lock (_sync)
        {
            if (_transferState == E87TransferState.OutOfService ||
                _associationState == E87AssociationState.Associated ||
                _reservationState == E87ReservationState.Reserved)
            {
                return false;
            }

            change = SetTransferLocked(E87TransferState.OutOfService, reason ?? nameof(TrySetOutOfService));
        }

        return Raise(TransferStateChanged, change);
    }

    public bool TrySetTransferState(E87TransferState target, string? reason = null)
    {
        if (target == E87TransferState.OutOfService)
        {
            return TrySetOutOfService(reason);
        }

        E87StateChangedEventArgs<E87TransferState>? change = null;
        lock (_sync)
        {
            if (_transferState == E87TransferState.OutOfService)
            {
                return false;
            }

            if (target == _transferState)
            {
                return false;
            }

            if (target == E87TransferState.ReadyToLoad && _associationState == E87AssociationState.Associated)
            {
                return false;
            }

            change = SetTransferLocked(target, reason ?? nameof(TrySetTransferState));
        }

        return Raise(TransferStateChanged, change);
    }

    public bool TrySetAccessMode(E87AccessMode mode, string? reason = null)
    {
        E87StateChangedEventArgs<E87AccessMode>? change = null;
        lock (_sync)
        {
            if (_transferState == E87TransferState.OutOfService)
            {
                return false;
            }

            if (_accessMode == mode)
            {
                return true;
            }

            E87AccessMode prev = _accessMode;
            _accessMode = mode;
            change = new E87StateChangedEventArgs<E87AccessMode>(prev, mode, reason ?? nameof(TrySetAccessMode));
        }

        AccessModeChanged?.Invoke(this, change);
        return true;
    }

    public bool TryReserve(string? reason = null)
    {
        E87StateChangedEventArgs<E87ReservationState>? change = null;
        lock (_sync)
        {
            if (_transferState == E87TransferState.OutOfService ||
                _reservationState == E87ReservationState.Reserved ||
                _associationState == E87AssociationState.Associated)
            {
                return false;
            }

            _reservationState = E87ReservationState.Reserved;
            change = new E87StateChangedEventArgs<E87ReservationState>(
                E87ReservationState.NotReserved,
                E87ReservationState.Reserved,
                reason ?? nameof(TryReserve));
        }

        return Raise(ReservationStateChanged, change);
    }

    public bool TryCancelReservation(string? reason = null)
    {
        E87StateChangedEventArgs<E87ReservationState>? change = null;
        lock (_sync)
        {
            if (_transferState == E87TransferState.OutOfService ||
                _reservationState != E87ReservationState.Reserved)
            {
                return false;
            }

            _reservationState = E87ReservationState.NotReserved;
            change = new E87StateChangedEventArgs<E87ReservationState>(
                E87ReservationState.Reserved,
                E87ReservationState.NotReserved,
                reason ?? nameof(TryCancelReservation));
        }

        return Raise(ReservationStateChanged, change);
    }

    public bool TryAssociate(string carrierId, string? reason = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(carrierId);
        E87StateChangedEventArgs<E87AssociationState>? assocChange = null;
        E87StateChangedEventArgs<E87ReservationState>? resChange = null;

        lock (_sync)
        {
            if (_transferState == E87TransferState.OutOfService)
            {
                return false;
            }

            if (_associationState == E87AssociationState.Associated)
            {
                return string.Equals(_associatedCarrierId, carrierId, StringComparison.Ordinal);
            }

            _associationState = E87AssociationState.Associated;
            _associatedCarrierId = carrierId;
            assocChange = new E87StateChangedEventArgs<E87AssociationState>(
                E87AssociationState.NotAssociated,
                E87AssociationState.Associated,
                reason ?? nameof(TryAssociate));

            if (_reservationState == E87ReservationState.Reserved)
            {
                _reservationState = E87ReservationState.NotReserved;
                resChange = new E87StateChangedEventArgs<E87ReservationState>(
                    E87ReservationState.Reserved,
                    E87ReservationState.NotReserved,
                    reason ?? nameof(TryAssociate));
            }
        }

        Raise(ReservationStateChanged, resChange);
        return Raise(AssociationStateChanged, assocChange);
    }

    public bool TryDisassociate(string? reason = null)
    {
        E87StateChangedEventArgs<E87AssociationState>? change = null;
        lock (_sync)
        {
            if (_associationState == E87AssociationState.NotAssociated)
            {
                return false;
            }

            _associationState = E87AssociationState.NotAssociated;
            _associatedCarrierId = null;
            change = new E87StateChangedEventArgs<E87AssociationState>(
                E87AssociationState.Associated,
                E87AssociationState.NotAssociated,
                reason ?? nameof(TryDisassociate));
        }

        return Raise(AssociationStateChanged, change);
    }

    private E87StateChangedEventArgs<E87TransferState> SetTransferLocked(E87TransferState target, string reason)
    {
        E87TransferState prev = _transferState;
        _transferState = target;
        return new E87StateChangedEventArgs<E87TransferState>(prev, target, reason);
    }

    private bool Raise<TState>(EventHandler<E87StateChangedEventArgs<TState>>? handler, E87StateChangedEventArgs<TState>? args)
        where TState : struct, Enum
    {
        if (args is null)
        {
            return false;
        }

        handler?.Invoke(this, args);
        return true;
    }
}
