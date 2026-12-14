namespace Kable.Gem300.Tests.E84;

using System.Threading.Tasks;
using Common.Testing.Traits;
using Shouldly;
using Kable.Gem300.E84;
using Kable.Gem300.E87;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class E84LoadPortBridgeTests
{
    [Theory]
    [InlineData(E87TransferState.ReadyToLoad, E87AccessMode.Auto, true, false)]
    [InlineData(E87TransferState.ReadyToLoad, E87AccessMode.Manual, false, false)]
    [InlineData(E87TransferState.TransferBlocked, E87AccessMode.Auto, false, true)]
    [InlineData(E87TransferState.ReadyToUnload, E87AccessMode.Auto, true, true)]
    [InlineData(E87TransferState.OutOfService, E87AccessMode.Auto, false, false)]
    public async Task Bridge_SyncsAvailabilityAndCarrierPresenceFromLoadPort(
        E87TransferState portState,
        E87AccessMode accessMode,
        bool expectedHoAvbl,
        bool expectedCarrierPresent)
    {
        var port = new InMemoryE84SignalPort();
        await using var controller = new E84HandshakeController(port);
        var loadPort = new E87LoadPortStateMachine(1, initialState: portState);
        if (portState != E87TransferState.OutOfService)
        {
            loadPort.TrySetAccessMode(accessMode);
        }

        using var bridge = new E84LoadPortBridge(controller, loadPort);
        await bridge.InitializeAsync();

        port.PassiveSignals.HasFlag(E84PassiveSignals.HoAvbl).ShouldBe(expectedHoAvbl);
        controller.IsCarrierPresent.ShouldBe(expectedCarrierPresent);
    }

    [Fact]
    public async Task Bridge_TransitionsLoadPortAcrossLoadAndUnloadHandoffs()
    {
        var port = new InMemoryE84SignalPort();
        await using var controller = new E84HandshakeController(port);
        var loadPort = new E87LoadPortStateMachine(1, initialState: E87TransferState.ReadyToLoad);
        using var bridge = new E84LoadPortBridge(controller, loadPort);
        await bridge.InitializeAsync();

        // E84 Load sequence -> LoadPort becomes TransferBlocked (HO_AVBL=0)
        port.SetActiveSignals(E84ActiveSignals.Valid | E84ActiveSignals.Cs0);
        port.SetActiveBit(E84ActiveSignals.TrReq, true);
        port.SetActiveBit(E84ActiveSignals.Busy, true);
        await controller.SetCarrierPresentAsync(true);
        port.SetActiveSignals(E84ActiveSignals.Valid | E84ActiveSignals.Cs0 | E84ActiveSignals.Compt);
        port.SetActiveSignals(E84ActiveSignals.None);

        loadPort.TransferState.ShouldBe(E87TransferState.TransferBlocked);
        port.PassiveSignals.HasFlag(E84PassiveSignals.HoAvbl).ShouldBeFalse();

        // Equipment finishes processing and releases carrier -> ReadyToUnload (HO_AVBL=1)
        loadPort.TryAssociate("CARR-E84").ShouldBeTrue();
        loadPort.TrySetTransferState(E87TransferState.ReadyToUnload).ShouldBeTrue();
        port.PassiveSignals.HasFlag(E84PassiveSignals.HoAvbl).ShouldBeTrue();
        controller.IsCarrierPresent.ShouldBeTrue();

        // E84 Unload sequence -> LoadPort disassociates and returns to ReadyToLoad
        port.SetActiveSignals(E84ActiveSignals.Valid | E84ActiveSignals.Cs0);
        port.PassiveSignals.HasFlag(E84PassiveSignals.UReq).ShouldBeTrue();
        port.SetActiveBit(E84ActiveSignals.TrReq, true);
        port.SetActiveBit(E84ActiveSignals.Busy, true);
        await controller.SetCarrierPresentAsync(false);
        port.SetActiveSignals(E84ActiveSignals.Valid | E84ActiveSignals.Cs0 | E84ActiveSignals.Compt);
        port.SetActiveSignals(E84ActiveSignals.None);

        loadPort.TransferState.ShouldBe(E87TransferState.ReadyToLoad);
        loadPort.AssociationState.ShouldBe(E87AssociationState.NotAssociated);
        port.PassiveSignals.HasFlag(E84PassiveSignals.HoAvbl).ShouldBeTrue();
    }
}
