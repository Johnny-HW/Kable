namespace Kable.Gem300.E87;

using System;
using System.Collections.Generic;
using Kable.Hsms.Secs2;

/// <summary>
/// Thread-safe SEMI E87 Carrier state machine tracking IDStatus, SlotMapStatus, AccessingStatus, and SlotMap.
/// </summary>
public sealed class E87CarrierStateMachine
{
    private readonly object _sync = new();
    private readonly Dictionary<string, SecsItem> _attributes = new(StringComparer.Ordinal);
    private E87SlotState[] _slotMap;
    private E87CarrierIdStatus _idStatus = E87CarrierIdStatus.IdNotRead;
    private E87SlotMapStatus _slotMapStatus = E87SlotMapStatus.SlotMapNotRead;
    private E87AccessingStatus _accessingStatus = E87AccessingStatus.NotAccessed;
    private bool _isPhysicallyPresent;

    public E87CarrierStateMachine(string carrierId, byte portId, int capacity = 25)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(carrierId);
        if (capacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity), "Carrier capacity must be >= 1.");
        }

        CarrierId = carrierId;
        PortId = portId;
        Capacity = capacity;
        _slotMap = new E87SlotState[capacity];
        Array.Fill(_slotMap, E87SlotState.Undefined);
    }

    public string CarrierId { get; }
    public byte PortId { get; }
    public int Capacity { get; }

    public E87CarrierIdStatus IdStatus { get { lock (_sync) return _idStatus; } }
    public E87SlotMapStatus SlotMapStatus { get { lock (_sync) return _slotMapStatus; } }
    public E87AccessingStatus AccessingStatus { get { lock (_sync) return _accessingStatus; } }
    public bool IsPhysicallyPresent { get { lock (_sync) return _isPhysicallyPresent; } }

    public IReadOnlyList<E87SlotState> SlotMap
    {
        get { lock (_sync) return [.. _slotMap]; }
    }

    public event EventHandler<E87StateChangedEventArgs<E87CarrierIdStatus>>? IdStatusChanged;
    public event EventHandler<E87StateChangedEventArgs<E87SlotMapStatus>>? SlotMapStatusChanged;
    public event EventHandler<E87StateChangedEventArgs<E87AccessingStatus>>? AccessingStatusChanged;

    public void MarkArrived()
    {
        lock (_sync)
        {
            _isPhysicallyPresent = true;
        }
    }

    public bool TryBeginIdVerification(bool bypass, string? reason = null)
    {
        E87StateChangedEventArgs<E87CarrierIdStatus>? change = null;
        lock (_sync)
        {
            if (_idStatus != E87CarrierIdStatus.IdNotRead)
            {
                return false;
            }

            E87CarrierIdStatus next = bypass
                ? E87CarrierIdStatus.IdVerificationOk
                : E87CarrierIdStatus.WaitingForHost;
            _idStatus = next;
            change = new E87StateChangedEventArgs<E87CarrierIdStatus>(
                E87CarrierIdStatus.IdNotRead,
                next,
                reason ?? nameof(TryBeginIdVerification));
        }

        IdStatusChanged?.Invoke(this, change);
        return true;
    }

    public bool TryCompleteIdVerification(bool verified, string? reason = null)
    {
        E87StateChangedEventArgs<E87CarrierIdStatus>? change = null;
        lock (_sync)
        {
            if (_idStatus != E87CarrierIdStatus.WaitingForHost)
            {
                return false;
            }

            E87CarrierIdStatus next = verified
                ? E87CarrierIdStatus.IdVerificationOk
                : E87CarrierIdStatus.IdVerificationFailed;
            _idStatus = next;
            change = new E87StateChangedEventArgs<E87CarrierIdStatus>(
                E87CarrierIdStatus.WaitingForHost,
                next,
                reason ?? nameof(TryCompleteIdVerification));
        }

        IdStatusChanged?.Invoke(this, change);
        return true;
    }

    public bool TryBeginSlotMapVerification(IReadOnlyList<E87SlotState> slotMap, bool bypass, string? reason = null)
    {
        ArgumentNullException.ThrowIfNull(slotMap);
        if (slotMap.Count == 0 || slotMap.Count > Capacity)
        {
            return false;
        }

        E87StateChangedEventArgs<E87SlotMapStatus>? change = null;
        lock (_sync)
        {
            if (_slotMapStatus != E87SlotMapStatus.SlotMapNotRead)
            {
                return false;
            }

            _slotMap = [.. slotMap];
            E87SlotMapStatus next = bypass
                ? E87SlotMapStatus.SlotMapVerificationOk
                : E87SlotMapStatus.WaitingForHost;
            _slotMapStatus = next;
            change = new E87StateChangedEventArgs<E87SlotMapStatus>(
                E87SlotMapStatus.SlotMapNotRead,
                next,
                reason ?? nameof(TryBeginSlotMapVerification));
        }

        SlotMapStatusChanged?.Invoke(this, change);
        return true;
    }

    public bool TryCompleteSlotMapVerification(bool verified, IReadOnlyList<E87SlotState>? updatedSlotMap = null, string? reason = null)
    {
        if (updatedSlotMap is not null && (updatedSlotMap.Count == 0 || updatedSlotMap.Count > Capacity))
        {
            return false;
        }

        E87StateChangedEventArgs<E87SlotMapStatus>? change = null;
        lock (_sync)
        {
            if (_slotMapStatus != E87SlotMapStatus.WaitingForHost)
            {
                return false;
            }

            if (updatedSlotMap is not null)
            {
                _slotMap = [.. updatedSlotMap];
            }

            E87SlotMapStatus next = verified
                ? E87SlotMapStatus.SlotMapVerificationOk
                : E87SlotMapStatus.SlotMapVerificationFailed;
            _slotMapStatus = next;
            change = new E87StateChangedEventArgs<E87SlotMapStatus>(
                E87SlotMapStatus.WaitingForHost,
                next,
                reason ?? nameof(TryCompleteSlotMapVerification));
        }

        SlotMapStatusChanged?.Invoke(this, change);
        return true;
    }

    public bool TryStartAccess(string? reason = null)
    {
        E87StateChangedEventArgs<E87AccessingStatus>? change = null;
        lock (_sync)
        {
            if (_idStatus != E87CarrierIdStatus.IdVerificationOk ||
                _slotMapStatus != E87SlotMapStatus.SlotMapVerificationOk ||
                _accessingStatus != E87AccessingStatus.NotAccessed)
            {
                return false;
            }

            _accessingStatus = E87AccessingStatus.InAccess;
            change = new E87StateChangedEventArgs<E87AccessingStatus>(
                E87AccessingStatus.NotAccessed,
                E87AccessingStatus.InAccess,
                reason ?? nameof(TryStartAccess));
        }

        AccessingStatusChanged?.Invoke(this, change);
        return true;
    }

    public bool TryCompleteAccess(string? reason = null)
    {
        E87StateChangedEventArgs<E87AccessingStatus>? change = null;
        lock (_sync)
        {
            if (_accessingStatus != E87AccessingStatus.InAccess)
            {
                return false;
            }

            _accessingStatus = E87AccessingStatus.CarrierComplete;
            change = new E87StateChangedEventArgs<E87AccessingStatus>(
                E87AccessingStatus.InAccess,
                E87AccessingStatus.CarrierComplete,
                reason ?? nameof(TryCompleteAccess));
        }

        AccessingStatusChanged?.Invoke(this, change);
        return true;
    }

    public bool TryStopAccess(string? reason = null)
    {
        E87StateChangedEventArgs<E87AccessingStatus>? change = null;
        lock (_sync)
        {
            if (_accessingStatus is not (E87AccessingStatus.InAccess or E87AccessingStatus.NotAccessed))
            {
                return false;
            }

            E87AccessingStatus prev = _accessingStatus;
            _accessingStatus = E87AccessingStatus.CarrierStopped;
            change = new E87StateChangedEventArgs<E87AccessingStatus>(
                prev,
                E87AccessingStatus.CarrierStopped,
                reason ?? nameof(TryStopAccess));
        }

        AccessingStatusChanged?.Invoke(this, change);
        return true;
    }

    public void SetAttributes(IReadOnlyDictionary<string, SecsItem> attrs)
    {
        ArgumentNullException.ThrowIfNull(attrs);
        lock (_sync)
        {
            foreach (KeyValuePair<string, SecsItem> kvp in attrs)
            {
                _attributes[kvp.Key] = kvp.Value;
            }
        }
    }

    public IReadOnlyDictionary<string, SecsItem> SnapshotAttributes()
    {
        lock (_sync)
        {
            return new Dictionary<string, SecsItem>(_attributes, StringComparer.Ordinal);
        }
    }
}
