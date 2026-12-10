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

        sm.CommDelay = TimeSpan.FromSeconds(25);
        Assert.Equal(TimeSpan.FromSeconds(25), sm.CommDelay);
        Assert.Throws<ArgumentOutOfRangeException>(() => sm.CommDelay = TimeSpan.FromSeconds(-1));
    }

    [Fact]
    public void ControlTransitions_GoLocalGoRemoteGoOffline_WhenCommunicating()
    {
        var sm = CreateMachine();
        sm.EnableComm();
        sm.OnTransportSelected();
        sm.EstablishComm();

        Assert.True(sm.GoLocal());
        Assert.Equal(GemControlState.OnlineLocal, sm.ControlState);
        Assert.True(sm.IsOnline);
        Assert.False(sm.GoLocal());

        Assert.True(sm.GoRemote());
        Assert.Equal(GemControlState.OnlineRemote, sm.ControlState);
        Assert.True(sm.IsOnline);

        Assert.True(sm.GoOffline());
        Assert.Equal(GemControlState.EquipmentOffline, sm.ControlState);
        Assert.False(sm.IsOnline);
        Assert.False(sm.GoOffline());
    }

    [Fact]
    public void AttemptOnline_CompletesOnEstablishComm_AndFallsBackToHostOfflineOnDisconnect()
    {
        var sm = CreateMachine();
        sm.EnableComm();

        Assert.True(sm.GoLocal());
        Assert.Equal(GemControlState.AttemptOnline, sm.ControlState);

        sm.OnTransportSelected();
        Assert.True(sm.EstablishComm());
        Assert.Equal(GemControlState.OnlineLocal, sm.ControlState);

        var sm2 = CreateMachine();
        sm2.EnableComm();
        sm2.OnTransportSelected();
        Assert.True(sm2.GoRemote());
        Assert.Equal(GemControlState.AttemptOnline, sm2.ControlState);

        sm2.OnTransportDisconnected();
        Assert.Equal(GemControlState.HostOffline, sm2.ControlState);
    }

    [Fact]
    public void HostRequests_EnforceSemiE30Rules()
    {
        var sm = CreateMachine(defaultControlState: GemControlState.OnlineRemote);
        sm.EnableComm();
        sm.OnTransportSelected();
        sm.EstablishComm();

        Assert.False(sm.HostRequestOnline());
        Assert.False(sm.HostRequestOffline());

        Assert.True(sm.GoLocal());
        Assert.True(sm.HostRequestOffline());
        Assert.Equal(GemControlState.HostOffline, sm.ControlState);

        Assert.True(sm.HostRequestOnline());
        Assert.Equal(GemControlState.OnlineRemote, sm.ControlState);

        Assert.False(sm.HostRequestOnline());
    }

    [Fact]
    public void ProcessAndSpoolStates_TransitionAndRaiseEventsOutsideLock()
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

        Assert.True(sm.SetSpoolState(GemSpoolState.Active, "CommLost"));
        Assert.Equal(GemSpoolState.Active, sm.SpoolState);
        Assert.True(sm.SetSpoolState(GemSpoolState.Transmit));
        Assert.Equal(GemSpoolState.Transmit, sm.SpoolState);
        Assert.True(sm.SetSpoolState(GemSpoolState.Inactive));
        Assert.Equal(GemSpoolState.Inactive, sm.SpoolState);
    }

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
