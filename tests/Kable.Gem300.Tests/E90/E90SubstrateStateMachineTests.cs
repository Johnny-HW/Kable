namespace Kable.Gem300.Tests.E90;

using FluentAssertions;
using Kable.Gem300.E90;
using Xunit;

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
            sm.TryMarkLost().Should().BeTrue();
        }

        sm.TrySetTransportState(target).Should().Be(expectedResult);
        sm.TransportState.Should().Be(expectedState);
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
        sm.TryStartProcessing().Should().BeTrue();

        sm.TryCompleteProcessing(outcome).Should().Be(expectedSuccess);
        sm.ProcessingState.Should().Be(expectedSuccess ? outcome : E90SubstrateProcessingState.InProcess);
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
                sm.TryStartProcessing().Should().BeTrue();
                sm.TryAbortProcessing().Should().BeTrue();
                break;
            case E90SubstrateProcessingState.Stopped:
                sm.TryStartProcessing().Should().BeTrue();
                sm.TryStopProcessing().Should().BeTrue();
                break;
            case E90SubstrateProcessingState.Rejected:
                sm.TryReject().Should().BeTrue();
                break;
            case E90SubstrateProcessingState.Lost:
                sm.TryMarkLost().Should().BeTrue();
                break;
            case E90SubstrateProcessingState.Skipped:
                sm.TrySkip().Should().BeTrue();
                break;
            case E90SubstrateProcessingState.Processed:
                sm.TryStartProcessing().Should().BeTrue();
                sm.TryCompleteProcessing().Should().BeTrue();
                break;
        }

        sm.TryRecover(targetState).Should().Be(expectedSuccess);
        sm.ProcessingState.Should().Be(expectedSuccess ? targetState : initialExceptionState);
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
        sm.TryBeginIdConfirmation(bypass).Should().BeTrue();

        if (bypass)
        {
            sm.IdStatus.Should().Be(E90SubstrateIdStatus.Confirmed);
            sm.TryCompleteIdConfirmation(true).Should().BeFalse();
        }
        else
        {
            sm.IdStatus.Should().Be(E90SubstrateIdStatus.WaitingForHost);
            sm.TryCompleteIdConfirmation(hostConfirmed).Should().BeTrue();
            sm.IdStatus.Should().Be(expectedFinal);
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
            location.TryPlace("W01").Should().BeTrue();
        }

        location.TryPlace("W02").Should().Be(secondPlaceExpected);
        location.State.Should().Be(expectedState);

        if (secondPlaceExpected)
        {
            location.SubstrateId.Should().Be("W02");
            location.TryVacate(out string? vacated).Should().BeTrue();
            vacated.Should().Be("W02");
            location.State.Should().Be(E90LocationState.Unoccupied);
        }
    }
}
