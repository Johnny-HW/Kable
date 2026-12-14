namespace Kable.Gem300.Tests.E84;

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Common.Testing.Traits;
using System.Linq;
using Shouldly;
using Kable.Gem300.E84;
using Microsoft.Extensions.Time.Testing;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class E84HandshakeControllerTests
{
    [Theory]
    [InlineData(false, E84TransferType.Load, E84PassiveSignals.LReq)]
    [InlineData(true, E84TransferType.Unload, E84PassiveSignals.UReq)]
    public async Task FullPioHandshake_ExecutesLoadAndUnloadSequences(
        bool initialCarrierPresent,
        E84TransferType expectedType,
        E84PassiveSignals expectedRequestBit)
    {
        var tp = new FakeTimeProvider();
        var port = new InMemoryE84SignalPort();
        await using var controller = new E84HandshakeController(port, new E84Options { TimeProvider = tp }, initialCarrierPresent);
        var completed = new List<E84TransferCompletedEventArgs>();
        controller.TransferCompleted += (_, e) => completed.Add(e);

        await controller.StartAsync();
        port.PassiveSignals.ShouldBe(E84PassiveSignals.HoAvbl | E84PassiveSignals.Es);

        port.SetActiveSignals(E84ActiveSignals.Valid | E84ActiveSignals.Cs0);
        controller.State.ShouldBe(E84HandshakeState.WaitTrReq);
        controller.ActiveTransferType.ShouldBe(expectedType);
        port.PassiveSignals.HasFlag(expectedRequestBit).ShouldBeTrue();

        port.SetActiveBit(E84ActiveSignals.TrReq, true);
        controller.State.ShouldBe(E84HandshakeState.WaitBusyOn);
        port.PassiveSignals.HasFlag(E84PassiveSignals.Ready).ShouldBeTrue();

        port.SetActiveBit(E84ActiveSignals.Busy, true);
        controller.State.ShouldBe(E84HandshakeState.Transferring);

        await controller.SetCarrierPresentAsync(!initialCarrierPresent);
        controller.State.ShouldBe(E84HandshakeState.WaitBusyOff);
        port.PassiveSignals.HasFlag(expectedRequestBit).ShouldBeFalse();

        port.SetActiveSignals(E84ActiveSignals.Valid | E84ActiveSignals.Cs0 | E84ActiveSignals.Compt);
        controller.State.ShouldBe(E84HandshakeState.WaitValidOff);
        port.PassiveSignals.HasFlag(E84PassiveSignals.Ready).ShouldBeFalse();

        port.SetActiveSignals(E84ActiveSignals.None);
        controller.State.ShouldBe(E84HandshakeState.Idle);
        completed.Where(c => c.TransferType == expectedType && !c.ContinuousHandoff).ShouldHaveSingleItem();
    }

    [Theory]
    [InlineData(E84FaultCode.TP1Timeout)]
    [InlineData(E84FaultCode.TP2Timeout)]
    [InlineData(E84FaultCode.TP3Timeout)]
    [InlineData(E84FaultCode.TP4Timeout)]
    [InlineData(E84FaultCode.TP5Timeout)]
    [InlineData(E84FaultCode.TP6Timeout)]
    public async Task WatchdogTimers_TP1ThroughTP6_FaultWithHoAvblCleared(E84FaultCode expectedFault)
    {
        var tp = new FakeTimeProvider();
        var options = new E84Options
        {
            TP1 = TimeSpan.FromSeconds(2),
            TP2 = TimeSpan.FromSeconds(3),
            TP3 = TimeSpan.FromSeconds(10),
            TP4 = TimeSpan.FromSeconds(11),
            TP5 = TimeSpan.FromSeconds(4),
            TP6 = TimeSpan.FromSeconds(5),
            TimeProvider = tp
        };
        var port = new InMemoryE84SignalPort();
        await using var controller = new E84HandshakeController(port, options, initialCarrierPresent: false);
        await controller.StartAsync();

        port.SetActiveSignals(E84ActiveSignals.Valid | E84ActiveSignals.Cs0 | E84ActiveSignals.Cont);
        if (expectedFault == E84FaultCode.TP1Timeout)
        {
            tp.Advance(options.TP1);
            AssertFaulted(controller, port, E84FaultCode.TP1Timeout);
            return;
        }

        port.SetActiveBit(E84ActiveSignals.TrReq, true);
        if (expectedFault == E84FaultCode.TP2Timeout)
        {
            tp.Advance(options.TP2);
            AssertFaulted(controller, port, E84FaultCode.TP2Timeout);
            return;
        }

        port.SetActiveBit(E84ActiveSignals.Busy, true);
        if (expectedFault == E84FaultCode.TP3Timeout)
        {
            tp.Advance(options.TP3);
            AssertFaulted(controller, port, E84FaultCode.TP3Timeout);
            return;
        }

        await controller.SetCarrierPresentAsync(true);
        if (expectedFault == E84FaultCode.TP4Timeout)
        {
            tp.Advance(options.TP4);
            AssertFaulted(controller, port, E84FaultCode.TP4Timeout);
            return;
        }

        port.SetActiveSignals(E84ActiveSignals.Valid | E84ActiveSignals.Cs0 | E84ActiveSignals.Compt | E84ActiveSignals.Cont);
        if (expectedFault == E84FaultCode.TP5Timeout)
        {
            tp.Advance(options.TP5);
            AssertFaulted(controller, port, E84FaultCode.TP5Timeout);
            return;
        }

        port.SetActiveSignals(E84ActiveSignals.Cont);
        controller.State.ShouldBe(E84HandshakeState.WaitNextTransfer);
        tp.Advance(options.TP6);
        AssertFaulted(controller, port, E84FaultCode.TP6Timeout);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EmergencyStop_DropsEsAndHoAvbl_AndResetAsyncRecovers(bool viaExternalPassiveDrop)
    {
        var port = new InMemoryE84SignalPort();
        await using var controller = new E84HandshakeController(port);
        await controller.StartAsync();

        port.SetActiveSignals(E84ActiveSignals.Valid | E84ActiveSignals.Cs0);
        port.SetActiveBit(E84ActiveSignals.TrReq, true);
        controller.State.ShouldBe(E84HandshakeState.WaitBusyOn);

        if (viaExternalPassiveDrop)
        {
            port.SetPassiveSignals(port.PassiveSignals & ~E84PassiveSignals.Es);
        }
        else
        {
            await controller.TriggerEmergencyStopAsync("Light curtain breached");
        }

        controller.State.ShouldBe(E84HandshakeState.Faulted);
        controller.FaultCode.ShouldBe(E84FaultCode.EmergencyStop);
        port.PassiveSignals.ShouldBe(E84PassiveSignals.None);

        port.SetActiveSignals(E84ActiveSignals.None);
        await controller.ResetAsync();

        controller.State.ShouldBe(E84HandshakeState.Idle);
        controller.FaultCode.ShouldBe(E84FaultCode.None);
        port.PassiveSignals.ShouldBe(E84PassiveSignals.HoAvbl | E84PassiveSignals.Es);
    }

    private static void AssertFaulted(E84HandshakeController controller, InMemoryE84SignalPort port, E84FaultCode code)
    {
        controller.State.ShouldBe(E84HandshakeState.Faulted);
        controller.FaultCode.ShouldBe(code);
        port.PassiveSignals.HasFlag(E84PassiveSignals.HoAvbl).ShouldBeFalse();
        port.PassiveSignals.HasFlag(E84PassiveSignals.LReq).ShouldBeFalse();
        port.PassiveSignals.HasFlag(E84PassiveSignals.Ready).ShouldBeFalse();
    }
}
