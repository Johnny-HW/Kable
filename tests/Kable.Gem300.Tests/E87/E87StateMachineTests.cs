namespace Kable.Gem300.Tests.E87;

using System;
using FluentAssertions;
using Kable.Gem300.E87;
using Xunit;

public sealed class E87StateMachineTests
{
    [Theory]
    [InlineData(E87TransferState.OutOfService, false, E87TransferState.ReadyToLoad, true)]
    [InlineData(E87TransferState.OutOfService, true, E87TransferState.TransferBlocked, true)]
    [InlineData(E87TransferState.ReadyToLoad, false, E87TransferState.ReadyToLoad, false)]
    public void LoadPort_TrySetInService_TransitionsAsExpected(
        E87TransferState initial,
        bool hasCarrier,
        E87TransferState expectedState,
        bool expectedResult)
    {
        var port = new E87LoadPortStateMachine(1, initialState: initial);
        bool ok = port.TrySetInService(hasCarrier);

        ok.Should().Be(expectedResult);
        port.TransferState.Should().Be(expectedState);
    }

    [Theory]
    [InlineData(E87TransferState.OutOfService, E87TransferState.ReadyToLoad, false)]
    [InlineData(E87TransferState.ReadyToLoad, E87TransferState.TransferBlocked, true)]
    [InlineData(E87TransferState.TransferBlocked, E87TransferState.ReadyToUnload, true)]
    [InlineData(E87TransferState.ReadyToUnload, E87TransferState.ReadyToLoad, true)]
    [InlineData(E87TransferState.ReadyToLoad, E87TransferState.ReadyToLoad, false)]
    public void LoadPort_TransferTransitions_ValidateState(
        E87TransferState initial,
        E87TransferState target,
        bool expected)
    {
        var port = new E87LoadPortStateMachine(1, initialState: initial);
        port.TrySetTransferState(target).Should().Be(expected);
        if (expected)
        {
            port.TransferState.Should().Be(target);
        }
    }

    [Theory]
    [InlineData(E87TransferState.OutOfService, false, false, false)]
    [InlineData(E87TransferState.ReadyToLoad, false, false, true)]
    [InlineData(E87TransferState.ReadyToLoad, true, false, false)]
    [InlineData(E87TransferState.ReadyToLoad, false, true, false)]
    public void LoadPort_ReservationAndOutOfService_RespectGuards(
        E87TransferState initial,
        bool preReserve,
        bool preAssociate,
        bool expectReserveSuccess)
    {
        var port = new E87LoadPortStateMachine(1, initialState: initial);
        if (preReserve)
        {
            port.TryReserve().Should().BeTrue();
        }

        if (preAssociate)
        {
            port.TryAssociate("C1").Should().BeTrue();
        }

        port.TryReserve().Should().Be(expectReserveSuccess);

        if (preReserve || preAssociate || initial == E87TransferState.OutOfService)
        {
            port.TrySetOutOfService().Should().BeFalse();
        }
        else if (!expectReserveSuccess)
        {
            port.TrySetOutOfService().Should().BeFalse();
        }
        else
        {
            port.TrySetOutOfService().Should().BeFalse(); // now reserved
            port.TryCancelReservation().Should().BeTrue();
            port.TrySetOutOfService().Should().BeTrue();
        }
    }

    [Theory]
    [InlineData(E87TransferState.OutOfService, E87AccessMode.Manual, false)]
    [InlineData(E87TransferState.ReadyToLoad, E87AccessMode.Manual, true)]
    [InlineData(E87TransferState.ReadyToLoad, E87AccessMode.Auto, true)]
    public void LoadPort_AccessMode_RequiresInService(
        E87TransferState initial,
        E87AccessMode mode,
        bool expected)
    {
        var port = new E87LoadPortStateMachine(1, initialState: initial);
        port.TrySetAccessMode(mode).Should().Be(expected);
        if (expected)
        {
            port.AccessMode.Should().Be(mode);
        }
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, true, true)]
    [InlineData(false, false, false)]
    public void Carrier_IdVerification_SupportsBypassAndHostOutcomes(
        bool bypass,
        bool hostVerified,
        bool expectedOk)
    {
        var carrier = new E87CarrierStateMachine("CARR01", 1, 25);
        carrier.TryBeginIdVerification(bypass).Should().BeTrue();

        if (bypass)
        {
            carrier.IdStatus.Should().Be(E87CarrierIdStatus.IdVerificationOk);
            carrier.TryCompleteIdVerification(true).Should().BeFalse();
        }
        else
        {
            carrier.IdStatus.Should().Be(E87CarrierIdStatus.WaitingForHost);
            carrier.TryCompleteIdVerification(hostVerified).Should().BeTrue();
            carrier.IdStatus.Should().Be(expectedOk
                ? E87CarrierIdStatus.IdVerificationOk
                : E87CarrierIdStatus.IdVerificationFailed);
        }
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, true, true)]
    [InlineData(false, false, false)]
    public void Carrier_SlotMapVerification_SupportsBypassAndHostOutcomes(
        bool bypass,
        bool hostVerified,
        bool expectedOk)
    {
        var carrier = new E87CarrierStateMachine("CARR01", 1, 4);
        E87SlotState[] map =
        [
            E87SlotState.CorrectlyOccupied,
            E87SlotState.Empty,
            E87SlotState.CorrectlyOccupied,
            E87SlotState.Empty
        ];

        carrier.TryBeginSlotMapVerification(map, bypass).Should().BeTrue();
        if (bypass)
        {
            carrier.SlotMapStatus.Should().Be(E87SlotMapStatus.SlotMapVerificationOk);
        }
        else
        {
            carrier.SlotMapStatus.Should().Be(E87SlotMapStatus.WaitingForHost);
            carrier.TryCompleteSlotMapVerification(hostVerified).Should().BeTrue();
            carrier.SlotMapStatus.Should().Be(expectedOk
                ? E87SlotMapStatus.SlotMapVerificationOk
                : E87SlotMapStatus.SlotMapVerificationFailed);
        }
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, true)]
    public void Carrier_AccessingStatus_RequiresBothVerificationsOk(
        bool idOk,
        bool slotMapOk,
        bool expectInAccess)
    {
        var carrier = new E87CarrierStateMachine("CARR01", 1, 2);
        if (idOk)
        {
            carrier.TryBeginIdVerification(bypass: true);
        }

        if (slotMapOk)
        {
            carrier.TryBeginSlotMapVerification([E87SlotState.CorrectlyOccupied, E87SlotState.Empty], bypass: true);
        }

        carrier.TryStartAccess().Should().Be(expectInAccess);
        if (expectInAccess)
        {
            carrier.AccessingStatus.Should().Be(E87AccessingStatus.InAccess);
            carrier.TryCompleteAccess().Should().BeTrue();
            carrier.AccessingStatus.Should().Be(E87AccessingStatus.CarrierComplete);
        }
        else
        {
            carrier.AccessingStatus.Should().Be(E87AccessingStatus.NotAccessed);
            carrier.TryCompleteAccess().Should().BeFalse();
        }
    }
}
