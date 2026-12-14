namespace Kable.Gem300.Tests.E40;

using Common.Testing.Traits;
using Shouldly;
using Kable.Gem300.E40;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class E40StateMachineTests
{
    [Theory]
    [InlineData(E40ProcessJobState.Queued, true)]
    [InlineData(E40ProcessJobState.SettingUp, false)]
    [InlineData(E40ProcessJobState.WaitingForStart, true)]
    [InlineData(E40ProcessJobState.Processing, false)]
    [InlineData(E40ProcessJobState.ProcessComplete, false)]
    [InlineData(E40ProcessJobState.Pausing, false)]
    [InlineData(E40ProcessJobState.Paused, false)]
    [InlineData(E40ProcessJobState.Stopping, false)]
    [InlineData(E40ProcessJobState.Aborting, false)]
    [InlineData(E40ProcessJobState.Complete, true)]
    public void CanDequeue_MatchesExpectedStateMatrix(E40ProcessJobState state, bool expected)
    {
        var sm = new E40ProcessJobStateMachine("PJ01", state);
        sm.CanDequeue.ShouldBe(expected);
        sm.IsTerminal.ShouldBe(state == E40ProcessJobState.Complete);
    }

    [Theory]
    [InlineData(E40ProcessJobState.Queued, E40ProcessJobCommand.Start, false, E40ProcessJobState.Queued)]
    [InlineData(E40ProcessJobState.WaitingForStart, E40ProcessJobCommand.Start, true, E40ProcessJobState.Processing)]
    [InlineData(E40ProcessJobState.Processing, E40ProcessJobCommand.Pause, true, E40ProcessJobState.Pausing)]
    [InlineData(E40ProcessJobState.Paused, E40ProcessJobCommand.Pause, false, E40ProcessJobState.Paused)]
    [InlineData(E40ProcessJobState.Paused, E40ProcessJobCommand.Resume, true, E40ProcessJobState.Processing)]
    [InlineData(E40ProcessJobState.Processing, E40ProcessJobCommand.Resume, false, E40ProcessJobState.Processing)]
    [InlineData(E40ProcessJobState.Processing, E40ProcessJobCommand.Stop, true, E40ProcessJobState.Stopping)]
    [InlineData(E40ProcessJobState.Paused, E40ProcessJobCommand.Stop, true, E40ProcessJobState.Stopping)]
    [InlineData(E40ProcessJobState.Complete, E40ProcessJobCommand.Stop, false, E40ProcessJobState.Complete)]
    [InlineData(E40ProcessJobState.Processing, E40ProcessJobCommand.Abort, true, E40ProcessJobState.Aborting)]
    [InlineData(E40ProcessJobState.Aborting, E40ProcessJobCommand.Abort, false, E40ProcessJobState.Aborting)]
    [InlineData(E40ProcessJobState.Queued, E40ProcessJobCommand.Cancel, true, E40ProcessJobState.Complete)]
    [InlineData(E40ProcessJobState.WaitingForStart, E40ProcessJobCommand.Cancel, true, E40ProcessJobState.Complete)]
    [InlineData(E40ProcessJobState.Processing, E40ProcessJobCommand.Cancel, false, E40ProcessJobState.Processing)]
    public void Transitions_EnforceE40StateMatrix(
        E40ProcessJobState initialState,
        E40ProcessJobCommand command,
        bool expectedAccepted,
        E40ProcessJobState expectedState)
    {
        var sm = new E40ProcessJobStateMachine("PJ01", initialState);
        bool actual = command switch
        {
            E40ProcessJobCommand.Start => sm.TryStart(),
            E40ProcessJobCommand.Pause => sm.TryPause(),
            E40ProcessJobCommand.Resume => sm.TryResume(),
            E40ProcessJobCommand.Stop => sm.TryStop(),
            E40ProcessJobCommand.Abort => sm.TryAbort(),
            E40ProcessJobCommand.Cancel => sm.TryCancel(),
            _ => false
        };

        actual.ShouldBe(expectedAccepted);
        sm.State.ShouldBe(expectedState);
    }

    [Fact]
    public void Lifecycle_StepByStepTransitions_FireStateChangedEvents()
    {
        var sm = new E40ProcessJobStateMachine("PJ-LIFE");
        int events = 0;
        sm.StateChanged += (_, _) => events++;

        sm.TryBeginSetup().ShouldBeTrue();
        sm.TryCompleteSetup(startImmediately: false).ShouldBeTrue();
        sm.State.ShouldBe(E40ProcessJobState.WaitingForStart);

        sm.TryStart().ShouldBeTrue();
        sm.TryPause().ShouldBeTrue();
        sm.TryCompletePause().ShouldBeTrue();
        sm.State.ShouldBe(E40ProcessJobState.Paused);

        sm.TryResume().ShouldBeTrue();
        sm.TryCompleteProcess().ShouldBeTrue();
        sm.State.ShouldBe(E40ProcessJobState.ProcessComplete);

        sm.TryComplete().ShouldBeTrue();
        sm.State.ShouldBe(E40ProcessJobState.Complete);
        events.ShouldBe(8);
    }
}
