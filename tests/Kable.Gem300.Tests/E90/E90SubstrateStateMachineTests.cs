namespace Kable.Gem300.Tests.E90;

using Common.Testing.Traits;
using Shouldly;
using Kable.Gem300.E90;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class E90SubstrateStateMachineTests
{
    [Theory]
    [InlineData(E90SubstrateTransportState.AtWork, false, true, E90SubstrateTransportState.AtWork)]
    [InlineData(E90SubstrateTransportState.AtDestination, false, true, E90SubstrateTransportState.AtDestination)]
    [InlineData(E90SubstrateTransportState.AtSource, false, false, E90SubstrateTransportState.AtSource)]
    [InlineData(E90SubstrateTransportState.AtWork, true, false, E90SubstrateTransportState.AtSource)]
    public void TransportState_TransitionsRespectSameStateAndLostGuard(
        E90SubstrateTransportState target,
        bool markLostFirst,
        bool expectedResult,
        E90SubstrateTransportState expectedState)
    {
        var sm = new E90SubstrateStateMachine();
        if (markLostFirst)
        {
            sm.TryMarkLost().ShouldBeTrue();
        }

        sm.TrySetTransportState(target).ShouldBe(expectedResult);
        sm.TransportState.ShouldBe(expectedState);
    }

    [Theory]
    [InlineData(E90SubstrateProcessingState.Processed, true)]
    [InlineData(E90SubstrateProcessingState.Aborted, true)]
    [InlineData(E90SubstrateProcessingState.Stopped, true)]
    [InlineData(E90SubstrateProcessingState.Rejected, true)]
    [InlineData(E90SubstrateProcessingState.NeedsProcessing, false)]
    [InlineData(E90SubstrateProcessingState.Lost, false)]
    [InlineData(E90SubstrateProcessingState.Skipped, false)]
    public void ProcessingState_CompleteRequiresValidOutcome(
        E90SubstrateProcessingState outcome,
        bool expectedSuccess)
    {
        var sm = new E90SubstrateStateMachine();
        sm.TryStartProcessing().ShouldBeTrue();

        sm.TryCompleteProcessing(outcome).ShouldBe(expectedSuccess);
        sm.ProcessingState.ShouldBe(expectedSuccess ? outcome : E90SubstrateProcessingState.InProcess);
    }

    [Theory]
    [InlineData(E90SubstrateProcessingState.Aborted, E90SubstrateProcessingState.NeedsProcessing, true)]
    [InlineData(E90SubstrateProcessingState.Stopped, E90SubstrateProcessingState.NeedsProcessing, true)]
    [InlineData(E90SubstrateProcessingState.Rejected, E90SubstrateProcessingState.Skipped, true)]
    [InlineData(E90SubstrateProcessingState.Lost, E90SubstrateProcessingState.NeedsProcessing, true)]
    [InlineData(E90SubstrateProcessingState.Skipped, E90SubstrateProcessingState.NeedsProcessing, true)]
    [InlineData(E90SubstrateProcessingState.Aborted, E90SubstrateProcessingState.Lost, false)]
    [InlineData(E90SubstrateProcessingState.Aborted, E90SubstrateProcessingState.InProcess, false)]
    [InlineData(E90SubstrateProcessingState.Processed, E90SubstrateProcessingState.NeedsProcessing, false)]
    public void ProcessingState_RecoverValidatesSourceAndTargetStates(
        E90SubstrateProcessingState initialExceptionState,
        E90SubstrateProcessingState targetState,
        bool expectedSuccess)
    {
        var sm = new E90SubstrateStateMachine();
        switch (initialExceptionState)
        {
            case E90SubstrateProcessingState.Aborted:
                sm.TryStartProcessing().ShouldBeTrue();
                sm.TryAbortProcessing().ShouldBeTrue();
                break;
            case E90SubstrateProcessingState.Stopped:
                sm.TryStartProcessing().ShouldBeTrue();
                sm.TryStopProcessing().ShouldBeTrue();
                break;
            case E90SubstrateProcessingState.Rejected:
                sm.TryReject().ShouldBeTrue();
                break;
            case E90SubstrateProcessingState.Lost:
                sm.TryMarkLost().ShouldBeTrue();
                break;
            case E90SubstrateProcessingState.Skipped:
                sm.TrySkip().ShouldBeTrue();
                break;
            case E90SubstrateProcessingState.Processed:
                sm.TryStartProcessing().ShouldBeTrue();
                sm.TryCompleteProcessing().ShouldBeTrue();
                break;
        }

        sm.TryRecover(targetState).ShouldBe(expectedSuccess);
        sm.ProcessingState.ShouldBe(expectedSuccess ? targetState : initialExceptionState);
    }

    [Theory]
    [InlineData(true, true, E90SubstrateIdStatus.Confirmed)]
    [InlineData(false, true, E90SubstrateIdStatus.Confirmed)]
    [InlineData(false, false, E90SubstrateIdStatus.ConfirmationFailed)]
    public void IdStatus_SupportsBypassAndHostConfirmation(
        bool bypass,
        bool hostConfirmed,
        E90SubstrateIdStatus expectedFinal)
    {
        var sm = new E90SubstrateStateMachine();
        sm.TryBeginIdConfirmation(bypass).ShouldBeTrue();

        if (bypass)
        {
            sm.IdStatus.ShouldBe(E90SubstrateIdStatus.Confirmed);
            sm.TryCompleteIdConfirmation(true).ShouldBeFalse();
        }
        else
        {
            sm.IdStatus.ShouldBe(E90SubstrateIdStatus.WaitingForHost);
            sm.TryCompleteIdConfirmation(hostConfirmed).ShouldBeTrue();
            sm.IdStatus.ShouldBe(expectedFinal);
        }
    }

    [Theory]
    [InlineData(false, true, E90LocationState.Occupied)]
    [InlineData(true, false, E90LocationState.Occupied)]
    public void SubstrateLocation_PreventsDoublePlacement(
        bool preOccupied,
        bool secondPlaceExpected,
        E90LocationState expectedState)
    {
        var location = new E90SubstrateLocation("Chamber1", "ProcessChamber");
        if (preOccupied)
        {
            location.TryPlace("W01").ShouldBeTrue();
        }

        location.TryPlace("W02").ShouldBe(secondPlaceExpected);
        location.State.ShouldBe(expectedState);

        if (secondPlaceExpected)
        {
            location.SubstrateId.ShouldBe("W02");
            location.TryVacate(out string? vacated).ShouldBeTrue();
            vacated.ShouldBe("W02");
            location.State.ShouldBe(E90LocationState.Unoccupied);
        }
    }
}
