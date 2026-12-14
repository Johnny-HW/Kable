namespace Kable.Gem300.Tests.E94;

using Common.Testing.Traits;
using Shouldly;
using Kable.Gem300.E94;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class E94StateMachineTests
{
    [Theory]
    [InlineData(E94ControlJobState.Queued, true)]
    [InlineData(E94ControlJobState.Selected, false)]
    [InlineData(E94ControlJobState.WaitingForStart, false)]
    [InlineData(E94ControlJobState.Executing, false)]
    [InlineData(E94ControlJobState.Paused, false)]
    [InlineData(E94ControlJobState.Completed, true)]
    public void CanDelete_MatchesExpectedStateMatrix(E94ControlJobState state, bool expected)
    {
        var sm = new E94ControlJobStateMachine("CJ01", state);
        sm.CanDelete.ShouldBe(expected);
        sm.IsTerminal.ShouldBe(state == E94ControlJobState.Completed);
    }

    [Theory]
    [InlineData(E94ControlJobState.Queued, E94ControlJobCommand.Deselect, false, E94ControlJobState.Queued, E94CompletionOutcome.None)]
    [InlineData(E94ControlJobState.Selected, E94ControlJobCommand.Deselect, true, E94ControlJobState.Queued, E94CompletionOutcome.None)]
    [InlineData(E94ControlJobState.WaitingForStart, E94ControlJobCommand.Deselect, true, E94ControlJobState.Queued, E94CompletionOutcome.None)]
    [InlineData(E94ControlJobState.WaitingForStart, E94ControlJobCommand.Start, true, E94ControlJobState.Executing, E94CompletionOutcome.None)]
    [InlineData(E94ControlJobState.Executing, E94ControlJobCommand.Pause, true, E94ControlJobState.Paused, E94CompletionOutcome.None)]
    [InlineData(E94ControlJobState.Paused, E94ControlJobCommand.Pause, false, E94ControlJobState.Paused, E94CompletionOutcome.None)]
    [InlineData(E94ControlJobState.Paused, E94ControlJobCommand.Resume, true, E94ControlJobState.Executing, E94CompletionOutcome.None)]
    [InlineData(E94ControlJobState.Executing, E94ControlJobCommand.Stop, true, E94ControlJobState.Completed, E94CompletionOutcome.Stopped)]
    [InlineData(E94ControlJobState.Paused, E94ControlJobCommand.Abort, true, E94ControlJobState.Completed, E94CompletionOutcome.Aborted)]
    [InlineData(E94ControlJobState.WaitingForStart, E94ControlJobCommand.Cancel, true, E94ControlJobState.Completed, E94CompletionOutcome.Cancelled)]
    [InlineData(E94ControlJobState.Executing, E94ControlJobCommand.Cancel, false, E94ControlJobState.Executing, E94CompletionOutcome.None)]
    [InlineData(E94ControlJobState.Completed, E94ControlJobCommand.Abort, false, E94ControlJobState.Completed, E94CompletionOutcome.None)]
    public void Transitions_EnforceE94StateMatrix(
        E94ControlJobState initialState,
        E94ControlJobCommand command,
        bool expectedAccepted,
        E94ControlJobState expectedState,
        E94CompletionOutcome expectedOutcome)
    {
        var sm = new E94ControlJobStateMachine("CJ01", initialState);
        bool actual = command switch
        {
            E94ControlJobCommand.Deselect => sm.TryDeselect(),
            E94ControlJobCommand.Start => sm.TryStart(),
            E94ControlJobCommand.Pause => sm.TryPause(),
            E94ControlJobCommand.Resume => sm.TryResume(),
            E94ControlJobCommand.Stop => sm.TryStop(),
            E94ControlJobCommand.Abort => sm.TryAbort(),
            E94ControlJobCommand.Cancel => sm.TryCancel(),
            _ => false
        };

        actual.ShouldBe(expectedAccepted);
        sm.State.ShouldBe(expectedState);
        sm.Outcome.ShouldBe(expectedOutcome);
    }
}
