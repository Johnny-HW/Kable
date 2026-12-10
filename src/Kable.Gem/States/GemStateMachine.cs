namespace Kable.Gem.States;

using System;

/// <summary>
/// Thread-safe SEMI E30 state machine coordinating communication, control, spooling, and process states.
/// </summary>
public sealed partial class GemStateMachine
{
    private readonly object _sync = new();
    private readonly GemControlState _defaultOnlineState;
    private GemControlState _desiredOnlineState;
    private GemCommState _commState = GemCommState.Disabled;
    private GemControlState _controlState = GemControlState.EquipmentOffline;
    private GemSpoolState _spoolState = GemSpoolState.Inactive;
    private GemProcessState _processState = GemProcessState.Init;
    private TimeSpan _commDelay;
    private bool _isTransportSelected;

    public GemStateMachine() : this(new GemOptions()) { }

    public GemStateMachine(GemOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.EstablishCommDelay < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "EstablishCommDelay must be non-negative.");
        }

        _commDelay = options.EstablishCommDelay;
        _defaultOnlineState = IsOnlineSubstate(options.DefaultControlState)
            ? options.DefaultControlState
            : GemControlState.OnlineRemote;
        _desiredOnlineState = _defaultOnlineState;
    }

    public event EventHandler<GemStateChangedEventArgs<GemCommState>>? CommStateChanged;
    public event EventHandler<GemStateChangedEventArgs<GemControlState>>? ControlStateChanged;
    public event EventHandler<GemStateChangedEventArgs<GemSpoolState>>? SpoolStateChanged;
    public event EventHandler<GemStateChangedEventArgs<GemProcessState>>? ProcessStateChanged;

    public GemCommState CommState { get { lock (_sync) return _commState; } }
    public GemControlState ControlState { get { lock (_sync) return _controlState; } }
    public GemSpoolState SpoolState { get { lock (_sync) return _spoolState; } }
    public GemProcessState ProcessState { get { lock (_sync) return _processState; } }
    public bool IsCommunicating { get { lock (_sync) return _commState == GemCommState.Communicating; } }
    public bool IsOnline { get { lock (_sync) return IsOnlineSubstate(_controlState); } }
    public bool IsTransportSelected { get { lock (_sync) return _isTransportSelected; } }

    public TimeSpan CommDelay
    {
        get { lock (_sync) return _commDelay; }
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, TimeSpan.Zero);
            lock (_sync) _commDelay = value;
        }
    }

    public bool EnableComm()
    {
        GemStateChangedEventArgs<GemCommState>? commChange = null;
        lock (_sync)
        {
            if (_commState == GemCommState.Disabled)
            {
                commChange = SetCommLocked(
                    _isTransportSelected ? GemCommState.WaitCra : GemCommState.WaitCrFromHost,
                    nameof(EnableComm));
            }
        }

        return Raise(commChange);
    }

    public bool DisableComm()
    {
        GemStateChangedEventArgs<GemCommState>? commChange = null;
        GemStateChangedEventArgs<GemControlState>? controlChange = null;
        lock (_sync)
        {
            if (_commState != GemCommState.Disabled)
            {
                commChange = SetCommLocked(GemCommState.Disabled, nameof(DisableComm));
                if (_controlState == GemControlState.AttemptOnline)
                {
                    controlChange = SetControlLocked(GemControlState.HostOffline, nameof(DisableComm));
                }
            }
        }

        return Raise(commChange, controlChange);
    }

    public bool OnTransportSelected()
    {
        GemStateChangedEventArgs<GemCommState>? commChange = null;
        lock (_sync)
        {
            _isTransportSelected = true;
            if (_commState is GemCommState.WaitCrFromHost or GemCommState.WaitDelay)
            {
                commChange = SetCommLocked(GemCommState.WaitCra, nameof(OnTransportSelected));
            }
        }

        return Raise(commChange);
    }

    public bool OnTransportDisconnected()
    {
        GemStateChangedEventArgs<GemCommState>? commChange = null;
        GemStateChangedEventArgs<GemControlState>? controlChange = null;
        lock (_sync)
        {
            _isTransportSelected = false;
            if (_commState is GemCommState.Communicating or GemCommState.WaitCra or GemCommState.WaitDelay)
            {
                commChange = SetCommLocked(GemCommState.WaitCrFromHost, nameof(OnTransportDisconnected));
            }

            if (_controlState == GemControlState.AttemptOnline)
            {
                controlChange = SetControlLocked(GemControlState.HostOffline, nameof(OnTransportDisconnected));
            }
        }

        return Raise(commChange, controlChange);
    }

    public bool TriggerCommDelay()
    {
        GemStateChangedEventArgs<GemCommState>? commChange = null;
        lock (_sync)
        {
            if (_commState is GemCommState.WaitCra or GemCommState.WaitCrFromHost)
            {
                commChange = SetCommLocked(GemCommState.WaitDelay, nameof(TriggerCommDelay));
            }
        }

        return Raise(commChange);
    }

    public bool OnCommDelayElapsed()
    {
        GemStateChangedEventArgs<GemCommState>? commChange = null;
        lock (_sync)
        {
            if (_commState == GemCommState.WaitDelay)
            {
                commChange = SetCommLocked(
                    _isTransportSelected ? GemCommState.WaitCra : GemCommState.WaitCrFromHost,
                    nameof(OnCommDelayElapsed));
            }
        }

        return Raise(commChange);
    }

    public bool EstablishComm()
    {
        GemStateChangedEventArgs<GemCommState>? commChange = null;
        GemStateChangedEventArgs<GemControlState>? controlChange = null;
        lock (_sync)
        {
            if (_commState == GemCommState.Disabled)
            {
                return false;
            }

            if (_commState != GemCommState.Communicating)
            {
                commChange = SetCommLocked(GemCommState.Communicating, nameof(EstablishComm));
            }

            if (_controlState == GemControlState.AttemptOnline)
            {
                controlChange = SetControlLocked(_desiredOnlineState, nameof(EstablishComm));
            }
        }

        return Raise(commChange, controlChange);
    }

    public bool SetProcessState(GemProcessState newState, string? reason = null)
    {
        GemStateChangedEventArgs<GemProcessState>? change = null;
        lock (_sync)
        {
            if (_processState != newState)
            {
                change = new GemStateChangedEventArgs<GemProcessState>(_processState, newState, reason);
                _processState = newState;
            }
        }

        if (change == null) return false;
        ProcessStateChanged?.Invoke(this, change);
        return true;
    }

    public bool SetSpoolState(GemSpoolState newState, string? reason = null)
    {
        GemStateChangedEventArgs<GemSpoolState>? change = null;
        lock (_sync)
        {
            if (_spoolState != newState)
            {
                change = new GemStateChangedEventArgs<GemSpoolState>(_spoolState, newState, reason);
                _spoolState = newState;
            }
        }

        if (change == null) return false;
        SpoolStateChanged?.Invoke(this, change);
        return true;
    }

    private GemStateChangedEventArgs<GemCommState> SetCommLocked(GemCommState next, string reason)
    {
        var prev = _commState;
        _commState = next;
        return new GemStateChangedEventArgs<GemCommState>(prev, next, reason);
    }

    private bool Raise(GemStateChangedEventArgs<GemCommState>? commChange)
    {
        if (commChange == null) return false;
        CommStateChanged?.Invoke(this, commChange);
        return true;
    }

    private bool Raise(
        GemStateChangedEventArgs<GemCommState>? commChange,
        GemStateChangedEventArgs<GemControlState>? controlChange)
    {
        bool raised = Raise(commChange);
        return Raise(controlChange) || raised;
    }
}
