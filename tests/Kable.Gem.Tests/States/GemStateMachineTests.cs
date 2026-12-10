namespace Kable.Gem.Tests.States;

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Kable.Gem.States;
using Xunit;

public sealed class GemStateMachineTests
{
    private static GemStateMachine CreateMachine(
        GemControlState defaultControlState = GemControlState.OnlineRemote,
        TimeSpan? commDelay = null)
    {
        return new GemStateMachine(new GemOptions
        {
            DefaultControlState = defaultControlState,
            EstablishCommDelay = commDelay ?? TimeSpan.FromSeconds(10)
        });
    }

    [Fact]
    public void InitialState_HasExpectedDefaults()
    {
        var sm = CreateMachine(commDelay: TimeSpan.FromSeconds(15));

        Assert.Equal(GemCommState.Disabled, sm.CommState);
        Assert.Equal(GemControlState.EquipmentOffline, sm.ControlState);
        Assert.Equal(GemSpoolState.Inactive, sm.SpoolState);
        Assert.Equal(GemProcessState.Init, sm.ProcessState);
        Assert.Equal(TimeSpan.FromSeconds(15), sm.CommDelay);
        Assert.False(sm.IsCommunicating);
        Assert.False(sm.IsOnline);
    }

    [Fact]
    public void CommLifecycle_EnableSelectEstablishDisconnectDisable_TransitionsCorrectly()
    {
        var sm = CreateMachine();
        var transitions = new List<(GemCommState Prev, GemCommState Curr)>();
        sm.CommStateChanged += (_, e) => transitions.Add((e.PreviousState, e.CurrentState));

        Assert.False(sm.EstablishComm());
        Assert.True(sm.EnableComm());
        Assert.False(sm.EnableComm());
        Assert.Equal(GemCommState.WaitCrFromHost, sm.CommState);

        Assert.True(sm.OnTransportSelected());
        Assert.Equal(GemCommState.WaitCra, sm.CommState);

        Assert.True(sm.EstablishComm());
        Assert.Equal(GemCommState.Communicating, sm.CommState);
        Assert.True(sm.IsCommunicating);

        Assert.True(sm.GoRemote());
        Assert.Equal(GemControlState.OnlineRemote, sm.ControlState);

        Assert.True(sm.OnTransportDisconnected());
        Assert.Equal(GemCommState.WaitCrFromHost, sm.CommState);
        Assert.Equal(GemControlState.OnlineRemote, sm.ControlState);

        Assert.True(sm.DisableComm());
        Assert.Equal(GemCommState.Disabled, sm.CommState);
        Assert.False(sm.DisableComm());

        Assert.Equal(
            [
                (GemCommState.Disabled, GemCommState.WaitCrFromHost),
                (GemCommState.WaitCrFromHost, GemCommState.WaitCra),
                (GemCommState.WaitCra, GemCommState.Communicating),
                (GemCommState.Communicating, GemCommState.WaitCrFromHost),
                (GemCommState.WaitCrFromHost, GemCommState.Disabled)
            ],
            transitions);
    }

    [Fact]
    public void CommDelay_TriggerAndElapse_TransitionsThroughWaitDelay()
    {
        var sm = CreateMachine();
        sm.OnTransportSelected();
        sm.EnableComm();
        Assert.Equal(GemCommState.WaitCra, sm.CommState);

        Assert.True(sm.TriggerCommDelay());
        Assert.Equal(GemCommState.WaitDelay, sm.CommState);

        Assert.True(sm.OnCommDelayElapsed());
        Assert.Equal(GemCommState.WaitCra, sm.CommState);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(25, false)]
    [InlineData(-1, true)]
    [InlineData(-100, true)]
    public void CommDelay_SetValue_EnforcesNonNegativeConstraint(int seconds, bool shouldThrow)
    {
        var sm = CreateMachine();
        var value = TimeSpan.FromSeconds(seconds);

        if (shouldThrow)
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => sm.CommDelay = value);
        }
        else
        {
            sm.CommDelay = value;
            Assert.Equal(value, sm.CommDelay);
        }
    }

    [Theory]
    [InlineData(GemControlState.EquipmentOffline, GemControlState.OnlineLocal, true)]
    [InlineData(GemControlState.OnlineLocal, GemControlState.OnlineRemote, true)]
    [InlineData(GemControlState.OnlineRemote, GemControlState.EquipmentOffline, false)]
    public void ControlTransitions_WhenCommunicating_ApplyAndRejectDuplicates(
        GemControlState startState,
        GemControlState targetState,
        bool expectedOnline)
    {
        var sm = CreateMachine();
        sm.EnableComm();
        sm.OnTransportSelected();
        sm.EstablishComm();
        ApplyControlTarget(sm, startState);

        Assert.True(ApplyControlTarget(sm, targetState));
        Assert.Equal(targetState, sm.ControlState);
        Assert.Equal(expectedOnline, sm.IsOnline);
        Assert.False(ApplyControlTarget(sm, targetState));
    }

    [Theory]
    [InlineData(true, true, GemControlState.OnlineLocal)]
    [InlineData(false, true, GemControlState.OnlineRemote)]
    [InlineData(false, false, GemControlState.HostOffline)]
    [InlineData(true, false, GemControlState.HostOffline)]
    public void AttemptOnline_ResolvesExpectedStateOnEstablishOrDisconnect(
        bool targetLocal,
        bool completeViaEstablish,
        GemControlState expectedState)
    {
        var sm = CreateMachine();
        sm.EnableComm();
        if (!completeViaEstablish)
        {
            sm.OnTransportSelected();
        }

        Assert.True(targetLocal ? sm.GoLocal() : sm.GoRemote());
        Assert.Equal(GemControlState.AttemptOnline, sm.ControlState);

        if (completeViaEstablish)
        {
            sm.OnTransportSelected();
            Assert.True(sm.EstablishComm());
        }
        else
        {
            sm.OnTransportDisconnected();
        }

        Assert.Equal(expectedState, sm.ControlState);
    }

    [Theory]
    [InlineData(GemControlState.EquipmentOffline, true, GemControlState.OnlineRemote, false, GemControlState.EquipmentOffline)]
    [InlineData(GemControlState.EquipmentOffline, false, GemControlState.OnlineRemote, false, GemControlState.EquipmentOffline)]
    [InlineData(GemControlState.OnlineLocal, false, GemControlState.OnlineRemote, true, GemControlState.HostOffline)]
    [InlineData(GemControlState.OnlineRemote, false, GemControlState.OnlineRemote, true, GemControlState.HostOffline)]
    [InlineData(GemControlState.HostOffline, true, GemControlState.OnlineRemote, true, GemControlState.OnlineRemote)]
    [InlineData(GemControlState.HostOffline, true, GemControlState.OnlineLocal, true, GemControlState.OnlineLocal)]
    [InlineData(GemControlState.OnlineRemote, true, GemControlState.OnlineRemote, false, GemControlState.OnlineRemote)]
    [InlineData(GemControlState.HostOffline, false, GemControlState.OnlineRemote, false, GemControlState.HostOffline)]
    public void HostRequests_EnforceSemiE30Rules(
        GemControlState initialState,
        bool requestOnline,
        GemControlState defaultControlState,
        bool expectedAccepted,
        GemControlState expectedState)
    {
        var sm = CreateMachine(defaultControlState: defaultControlState);
        sm.EnableComm();
        sm.OnTransportSelected();
        sm.EstablishComm();
        ApplyControlTarget(sm, initialState);

        bool accepted = requestOnline ? sm.HostRequestOnline() : sm.HostRequestOffline();

        Assert.Equal(expectedAccepted, accepted);
        Assert.Equal(expectedState, sm.ControlState);
    }

    [Fact]
    public void ProcessState_Transition_RaisesEventOutsideLock()
    {
        var sm = CreateMachine();
        GemProcessState? observedInsideCallback = null;
        sm.ProcessStateChanged += (_, e) =>
        {
            observedInsideCallback = sm.ProcessState;
            Assert.Equal(GemProcessState.Init, e.PreviousState);
            Assert.Equal(GemProcessState.Executing, e.CurrentState);
        };

        Assert.True(sm.SetProcessState(GemProcessState.Executing, "StartLot"));
        Assert.False(sm.SetProcessState(GemProcessState.Executing));
        Assert.Equal(GemProcessState.Executing, observedInsideCallback);
    }

    [Theory]
    [InlineData(GemSpoolState.Inactive, GemSpoolState.Active, true)]
    [InlineData(GemSpoolState.Active, GemSpoolState.Transmit, true)]
    [InlineData(GemSpoolState.Transmit, GemSpoolState.Inactive, true)]
    [InlineData(GemSpoolState.Active, GemSpoolState.Active, false)]
    public void SpoolState_Transitions_UpdateStateAndIgnoreDuplicates(
        GemSpoolState initialState,
        GemSpoolState targetState,
        bool expectedChanged)
    {
        var sm = CreateMachine();
        if (initialState != GemSpoolState.Inactive)
        {
            sm.SetSpoolState(initialState, "Setup");
        }

        Assert.Equal(expectedChanged, sm.SetSpoolState(targetState, "Transition"));
        Assert.Equal(targetState, sm.SpoolState);
    }

    private static bool ApplyControlTarget(GemStateMachine sm, GemControlState target) => target switch
    {
        GemControlState.OnlineLocal => sm.GoLocal(),
        GemControlState.OnlineRemote => sm.GoRemote(),
        GemControlState.EquipmentOffline => sm.GoOffline(),
        GemControlState.HostOffline => sm.GoLocal() && sm.HostRequestOffline(),
        _ => throw new ArgumentOutOfRangeException(nameof(target), target, null)
    };

    [Fact]
    public async Task ConcurrentTransitions_RemainConsistent()
    {
        var sm = CreateMachine();
        sm.EnableComm();
        sm.OnTransportSelected();
        sm.EstablishComm();

        Task[] workers = new Task[8];
        for (int i = 0; i < workers.Length; i++)
        {
            int workerId = i;
            workers[i] = Task.Run(() =>
            {
                for (int step = 0; step < 200; step++)
                {
                    if ((workerId + step) % 2 == 0)
                    {
                        sm.GoLocal();
                        sm.SetProcessState(GemProcessState.Executing);
                    }
                    else
                    {
                        sm.GoRemote();
                        sm.SetProcessState(GemProcessState.Idle);
                    }
                }
            });
        }

        await Task.WhenAll(workers);
        Assert.True(sm.IsCommunicating);
        Assert.True(sm.IsOnline);
    }
}
