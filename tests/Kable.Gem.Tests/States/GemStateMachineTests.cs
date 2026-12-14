namespace Kable.Gem.Tests.States;

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Kable.Gem.States;
using Common.Testing.Traits;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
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

        sm.CommState.ShouldBe(GemCommState.Disabled);
        sm.ControlState.ShouldBe(GemControlState.EquipmentOffline);
        sm.SpoolState.ShouldBe(GemSpoolState.Inactive);
        sm.ProcessState.ShouldBe(GemProcessState.Init);
        sm.CommDelay.ShouldBe(TimeSpan.FromSeconds(15));
        sm.IsCommunicating.ShouldBeFalse();
        sm.IsOnline.ShouldBeFalse();
    }

    [Fact]
    public void CommLifecycle_EnableSelectEstablishDisconnectDisable_TransitionsCorrectly()
    {
        var sm = CreateMachine();
        var transitions = new List<(GemCommState Prev, GemCommState Curr)>();
        sm.CommStateChanged += (_, e) => transitions.Add((e.PreviousState, e.CurrentState));

        sm.EstablishComm().ShouldBeFalse();
        sm.EnableComm().ShouldBeTrue();
        sm.EnableComm().ShouldBeFalse();
        sm.CommState.ShouldBe(GemCommState.WaitCrFromHost);

        sm.OnTransportSelected().ShouldBeTrue();
        sm.CommState.ShouldBe(GemCommState.WaitCra);

        sm.EstablishComm().ShouldBeTrue();
        sm.CommState.ShouldBe(GemCommState.Communicating);
        sm.IsCommunicating.ShouldBeTrue();

        sm.GoRemote().ShouldBeTrue();
        sm.ControlState.ShouldBe(GemControlState.OnlineRemote);

        sm.OnTransportDisconnected().ShouldBeTrue();
        sm.CommState.ShouldBe(GemCommState.WaitCrFromHost);
        sm.ControlState.ShouldBe(GemControlState.OnlineRemote);

        sm.DisableComm().ShouldBeTrue();
        sm.CommState.ShouldBe(GemCommState.Disabled);
        sm.DisableComm().ShouldBeFalse();

        transitions.ShouldBe([
                (GemCommState.Disabled, GemCommState.WaitCrFromHost),
                (GemCommState.WaitCrFromHost, GemCommState.WaitCra),
                (GemCommState.WaitCra, GemCommState.Communicating),
                (GemCommState.Communicating, GemCommState.WaitCrFromHost),
                (GemCommState.WaitCrFromHost, GemCommState.Disabled)
            ]);
    }

    [Fact]
    public void CommDelay_TriggerAndElapse_TransitionsThroughWaitDelay()
    {
        var sm = CreateMachine();
        sm.OnTransportSelected();
        sm.EnableComm();
        sm.CommState.ShouldBe(GemCommState.WaitCra);

        sm.TriggerCommDelay().ShouldBeTrue();
        sm.CommState.ShouldBe(GemCommState.WaitDelay);

        sm.OnCommDelayElapsed().ShouldBeTrue();
        sm.CommState.ShouldBe(GemCommState.WaitCra);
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
            Should.Throw<ArgumentOutOfRangeException>(() => sm.CommDelay = value);
        }
        else
        {
            sm.CommDelay = value;
            sm.CommDelay.ShouldBe(value);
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

        (ApplyControlTarget(sm, targetState)).ShouldBeTrue();
        sm.ControlState.ShouldBe(targetState);
        sm.IsOnline.ShouldBe(expectedOnline);
        (ApplyControlTarget(sm, targetState)).ShouldBeFalse();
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

        (targetLocal ? sm.GoLocal() : sm.GoRemote()).ShouldBeTrue();
        sm.ControlState.ShouldBe(GemControlState.AttemptOnline);

        if (completeViaEstablish)
        {
            sm.OnTransportSelected();
            sm.EstablishComm().ShouldBeTrue();
        }
        else
        {
            sm.OnTransportDisconnected();
        }

        sm.ControlState.ShouldBe(expectedState);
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

        accepted.ShouldBe(expectedAccepted);
        sm.ControlState.ShouldBe(expectedState);
    }

    [Fact]
    public void ProcessState_Transition_RaisesEventOutsideLock()
    {
        var sm = CreateMachine();
        GemProcessState? observedInsideCallback = null;
        sm.ProcessStateChanged += (_, e) =>
        {
            observedInsideCallback = sm.ProcessState;
            e.PreviousState.ShouldBe(GemProcessState.Init);
            e.CurrentState.ShouldBe(GemProcessState.Executing);
        };

        (sm.SetProcessState(GemProcessState.Executing, "StartLot")).ShouldBeTrue();
        sm.SetProcessState(GemProcessState.Executing).ShouldBeFalse();
        observedInsideCallback.ShouldBe(GemProcessState.Executing);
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

        (sm.SetSpoolState(targetState, "Transition")).ShouldBe(expectedChanged);
        sm.SpoolState.ShouldBe(targetState);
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
        sm.IsCommunicating.ShouldBeTrue();
        sm.IsOnline.ShouldBeTrue();
    }
}
