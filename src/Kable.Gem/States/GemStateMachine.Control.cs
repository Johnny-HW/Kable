namespace Kable.Gem.States;

public sealed partial class GemStateMachine
{
    public bool GoOffline()
    {
        GemStateChangedEventArgs<GemControlState>? controlChange = null;
        lock (_sync)
        {
            if (_controlState != GemControlState.EquipmentOffline)
            {
                controlChange = SetControlLocked(GemControlState.EquipmentOffline, nameof(GoOffline));
            }
        }

        return Raise(controlChange);
    }

    public bool GoLocal() => GoOnlineSubstate(GemControlState.OnlineLocal, nameof(GoLocal));
    public bool GoRemote() => GoOnlineSubstate(GemControlState.OnlineRemote, nameof(GoRemote));

    public bool CompleteAttemptOnline(bool accepted)
    {
        GemStateChangedEventArgs<GemControlState>? controlChange = null;
        lock (_sync)
        {
            if (_controlState == GemControlState.AttemptOnline)
            {
                var next = accepted ? _desiredOnlineState : GemControlState.HostOffline;
                controlChange = SetControlLocked(next, nameof(CompleteAttemptOnline));
            }
        }

        return Raise(controlChange);
    }

    public bool HostRequestOffline()
    {
        GemStateChangedEventArgs<GemControlState>? controlChange = null;
        lock (_sync)
        {
            if (_controlState is GemControlState.OnlineLocal or GemControlState.OnlineRemote or GemControlState.AttemptOnline)
            {
                controlChange = SetControlLocked(GemControlState.HostOffline, nameof(HostRequestOffline));
            }
        }

        return Raise(controlChange);
    }

    public bool HostRequestOnline()
    {
        GemStateChangedEventArgs<GemControlState>? controlChange = null;
        lock (_sync)
        {
            if (_controlState == GemControlState.HostOffline && _commState == GemCommState.Communicating)
            {
                controlChange = SetControlLocked(_defaultOnlineState, nameof(HostRequestOnline));
            }
        }

        return Raise(controlChange);
    }

    private bool GoOnlineSubstate(GemControlState targetSubstate, string reason)
    {
        GemStateChangedEventArgs<GemControlState>? controlChange = null;
        lock (_sync)
        {
            _desiredOnlineState = targetSubstate;
            if (_controlState == targetSubstate)
            {
                return false;
            }

            var next = _commState == GemCommState.Communicating ? targetSubstate : GemControlState.AttemptOnline;
            if (_controlState != next)
            {
                controlChange = SetControlLocked(next, reason);
            }
        }

        return Raise(controlChange);
    }

    private GemStateChangedEventArgs<GemControlState> SetControlLocked(GemControlState next, string reason)
    {
        var prev = _controlState;
        _controlState = next;
        return new GemStateChangedEventArgs<GemControlState>(prev, next, reason);
    }

    private bool Raise(GemStateChangedEventArgs<GemControlState>? controlChange)
    {
        if (controlChange == null) return false;
        ControlStateChanged?.Invoke(this, controlChange);
        return true;
    }

    private static bool IsOnlineSubstate(GemControlState state)
        => state is GemControlState.OnlineLocal or GemControlState.OnlineRemote;
}
