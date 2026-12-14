namespace Kable.Gem300.Tests.E87;

using System;
using Common.Testing.Traits;
using Shouldly;
using Kable.Gem300.E87;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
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

        ok.ShouldBe(expectedResult);
        port.TransferState.ShouldBe(expectedState);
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
        port.TrySetTransferState(target).ShouldBe(expected);
        if (expected)
        {
            port.TransferState.ShouldBe(target);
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
            port.TryReserve().ShouldBeTrue();
        }

        if (preAssociate)
        {
            port.TryAssociate("C1").ShouldBeTrue();
        }

        port.TryReserve().ShouldBe(expectReserveSuccess);

        if (preReserve || preAssociate || initial == E87TransferState.OutOfService)
        {
            port.TrySetOutOfService().ShouldBeFalse();
        }
        else if (!expectReserveSuccess)
        {
            port.TrySetOutOfService().ShouldBeFalse();
        }
        else
        {
            port.TrySetOutOfService().ShouldBeFalse(); // now reserved
            port.TryCancelReservation().ShouldBeTrue();
            port.TrySetOutOfService().ShouldBeTrue();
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
        port.TrySetAccessMode(mode).ShouldBe(expected);
        if (expected)
        {
            port.AccessMode.ShouldBe(mode);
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
        carrier.TryBeginIdVerification(bypass).ShouldBeTrue();

        if (bypass)
        {
            carrier.IdStatus.ShouldBe(E87CarrierIdStatus.IdVerificationOk);
            carrier.TryCompleteIdVerification(true).ShouldBeFalse();
        }
        else
        {
            carrier.IdStatus.ShouldBe(E87CarrierIdStatus.WaitingForHost);
            carrier.TryCompleteIdVerification(hostVerified).ShouldBeTrue();
            carrier.IdStatus.ShouldBe(expectedOk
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

        carrier.TryBeginSlotMapVerification(map, bypass).ShouldBeTrue();
        if (bypass)
        {
            carrier.SlotMapStatus.ShouldBe(E87SlotMapStatus.SlotMapVerificationOk);
        }
        else
        {
            carrier.SlotMapStatus.ShouldBe(E87SlotMapStatus.WaitingForHost);
            carrier.TryCompleteSlotMapVerification(hostVerified).ShouldBeTrue();
            carrier.SlotMapStatus.ShouldBe(expectedOk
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

        carrier.TryStartAccess().ShouldBe(expectInAccess);
        if (expectInAccess)
        {
            carrier.AccessingStatus.ShouldBe(E87AccessingStatus.InAccess);
            carrier.TryCompleteAccess().ShouldBeTrue();
            carrier.AccessingStatus.ShouldBe(E87AccessingStatus.CarrierComplete);
        }
        else
        {
            carrier.AccessingStatus.ShouldBe(E87AccessingStatus.NotAccessed);
            carrier.TryCompleteAccess().ShouldBeFalse();
        }
    }
}
