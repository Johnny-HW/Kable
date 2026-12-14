namespace Kable.Gem.Tests.G1;

using System;
using Kable.Gem.Abstractions;
using Kable.Gem.Data;
using Kable.Gem.Models;
using Kable.Gem.States;
using Kable.Hsms.Secs2;
using Microsoft.Extensions.Time.Testing;
using Common.Testing.Traits;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class GemVariableTests
{
    private static (GemVariableRegistry Registry, GemVariableHandlers Handlers, GemStateMachine States) CreateContext()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 11, 10, 20, 30, 450, TimeSpan.Zero));
        var options = new GemOptions
        {
            DeviceId = 42,
            EstablishCommDelay = TimeSpan.FromSeconds(15),
            MaxSpoolTransmit = 25,
            SpoolFullPolicy = GemSpoolFullPolicy.Overwrite,
            TimeProvider = clock
        };
        var sm = new GemStateMachine(options);
        var clockService = new GemClockService(options);
        var registry = new GemVariableRegistry(options, sm, clockService);
        var handlers = new GemVariableHandlers(registry);
        return (registry, handlers, sm);
    }

    [Fact]
    public void StandardVariables_AreAutoWiredAndReflectLiveState()
    {
        var (registry, _, sm) = CreateContext();
        sm.EnableComm();
        sm.OnTransportSelected();
        sm.EstablishComm();
        sm.GoLocal();
        sm.SetProcessState(GemProcessState.Executing);

        (registry.TryGetValue(GemVariableRegistry.ClockSvid, out SecsItem? clockVal)).ShouldBeTrue();
        clockVal!.GetString().ShouldBe("2026121110203045");

        (registry.TryGetValue(GemVariableRegistry.ControlStateSvid, out SecsItem? ctrlVal)).ShouldBeTrue();
        ctrlVal!.GetU1().ShouldBe((byte)GemControlState.OnlineLocal);

        (registry.TryGetValue(GemVariableRegistry.PreviousControlStateSvid, out SecsItem? prevCtrlVal)).ShouldBeTrue();
        prevCtrlVal!.GetU1().ShouldBe((byte)GemControlState.EquipmentOffline);

        (registry.TryGetValue(GemVariableRegistry.ProcessStateSvid, out SecsItem? procVal)).ShouldBeTrue();
        procVal!.GetU1().ShouldBe((byte)GemProcessState.Executing);

        (registry.TryGetValue(GemVariableRegistry.PreviousProcessStateSvid, out SecsItem? prevProcVal)).ShouldBeTrue();
        prevProcVal!.GetU1().ShouldBe((byte)GemProcessState.Init);

        (registry.TryGetValue(GemVariableRegistry.EstablishCommTimeoutEcid, out SecsItem? delayVal)).ShouldBeTrue();
        delayVal!.GetU2().ShouldBe((ushort)15);
    }

    [Fact]
    public void S1F3_SelectedAndAll_ReturnsValuesAndEmptyListForUnknown()
    {
        var (registry, handlers, _) = CreateContext();
        int counter = 10;
        registry.RegisterSvid(100, "DynamicCounter", SecsItemFormat.U4, () => SecsItem.U4((uint)++counter), "cnt");

        SecsItem s1f4Selected = handlers.HandleS1F3(SecsItem.L(SecsItem.U4(100), SecsItem.U4(999999)));
        s1f4Selected.Format.ShouldBe(SecsItemFormat.List);
        s1f4Selected.Count.ShouldBe(2);
        s1f4Selected[0].GetU4().ShouldBe((uint)11);
        s1f4Selected[1].Format.ShouldBe(SecsItemFormat.List);
        s1f4Selected[1].Count.ShouldBe(0);

        SecsItem s1f4All = handlers.HandleS1F3(SecsItem.L());
        (s1f4All.Count >= 8).ShouldBeTrue();
    }

    [Fact]
    public void S1F11_Namelist_ReturnsMetadataAndEmptyFieldsForUnknown()
    {
        var (registry, handlers, _) = CreateContext();
        registry.RegisterSvid(200, "Pressure", SecsItem.F8(1.5), "Torr");

        SecsItem s1f12 = handlers.HandleS1F11(SecsItem.L(SecsItem.U4(200), SecsItem.U4(88888)));
        s1f12.Count.ShouldBe(2);

        s1f12[0][0].GetU4().ShouldBe((uint)200);
        s1f12[0][1].GetString().ShouldBe("Pressure");
        s1f12[0][2].GetString().ShouldBe("Torr");

        s1f12[1][0].GetU4().ShouldBe((uint)88888);
        s1f12[1][1].GetString().ShouldBe(string.Empty);
        s1f12[1][2].GetString().ShouldBe(string.Empty);

        SecsItem s1f12All = handlers.HandleS1F11(SecsItem.L());
        (s1f12All.Count >= 8).ShouldBeTrue();
    }

    [Fact]
    public void S2F13_And_S2F29_ReturnEcValuesAndNamelist()
    {
        var (registry, handlers, _) = CreateContext();
        registry.RegisterEcid(new GemVariableDefinition(
            Id: 500,
            Name: "TempSetpoint",
            Format: SecsItemFormat.F8,
            Units: "C",
            Kind: GemVariableKind.Ecid,
            DefaultValue: SecsItem.F8(25.0),
            MinValue: SecsItem.F8(10.0),
            MaxValue: SecsItem.F8(100.0)));

        SecsItem s2f14 = handlers.HandleS2F13(SecsItem.L(SecsItem.U4(500), SecsItem.U4(77777)));
        s2f14.Count.ShouldBe(2);
        s2f14[0].GetF8().ShouldBe(25.0);
        s2f14[1].Count.ShouldBe(0);

        SecsItem s2f30 = handlers.HandleS2F29(SecsItem.L(SecsItem.U4(500)));
        s2f30.Items.ShouldHaveSingleItem();
        SecsItem entry = s2f30[0];
        entry[0].GetU4().ShouldBe((uint)500);
        entry[1].GetString().ShouldBe("TempSetpoint");
        entry[2].GetF8().ShouldBe(10.0);
        entry[3].GetF8().ShouldBe(100.0);
        entry[4].GetF8().ShouldBe(25.0);
        entry[5].GetString().ShouldBe("C");
    }

    [Fact]
    public void S2F15_ValidatesLimitsAndUnknownIdsAtomically()
    {
        var (registry, handlers, sm) = CreateContext();
        registry.RegisterEcid(new GemVariableDefinition(
            Id: 501,
            Name: "PowerLimit",
            Format: SecsItemFormat.U4,
            Units: "W",
            Kind: GemVariableKind.Ecid,
            DefaultValue: SecsItem.U4(50),
            MinValue: SecsItem.U4(10),
            MaxValue: SecsItem.U4(100)));

        // Out of range alongside valid ECID -> EAC 3, neither updated
        SecsItem s2f16OutOfRange = handlers.HandleS2F15(SecsItem.L(
            SecsItem.L(SecsItem.U4(GemVariableRegistry.EstablishCommTimeoutEcid), SecsItem.U2(30)),
            SecsItem.L(SecsItem.U4(501), SecsItem.U4(200))));
        s2f16OutOfRange.GetBytes()[0].ShouldBe((byte)3);
        sm.CommDelay.ShouldBe(TimeSpan.FromSeconds(15));
        (registry.TryGetValue(501, out SecsItem? v501)).ShouldBeTrue();
        v501!.GetU4().ShouldBe((uint)50);

        // Unknown ECID -> EAC 1, valid ECID not updated
        SecsItem s2f16Unknown = handlers.HandleS2F15(SecsItem.L(
            SecsItem.L(SecsItem.U4(501), SecsItem.U4(75)),
            SecsItem.L(SecsItem.U4(999999), SecsItem.U4(1))));
        s2f16Unknown.GetBytes()[0].ShouldBe((byte)1);
        (registry.TryGetValue(501, out v501)).ShouldBeTrue();
        v501!.GetU4().ShouldBe((uint)50);

        // Valid update -> EAC 0, both updated and wired callback updates stateMachine
        SecsItem s2f16Ok = handlers.HandleS2F15(SecsItem.L(
            SecsItem.L(SecsItem.U4(GemVariableRegistry.EstablishCommTimeoutEcid), SecsItem.U2(45)),
            SecsItem.L(SecsItem.U4(501), SecsItem.U4(80))));
        s2f16Ok.GetBytes()[0].ShouldBe((byte)0);
        sm.CommDelay.ShouldBe(TimeSpan.FromSeconds(45));
        (registry.TryGetValue(501, out v501)).ShouldBeTrue();
        v501!.GetU4().ShouldBe((uint)80);
    }

    [Fact]
    public void MalformedBodies_ThrowFormatException()
    {
        var (_, handlers, _) = CreateContext();

        Should.Throw<FormatException>(() => handlers.HandleS1F3(SecsItem.U4(1)));
        Should.Throw<FormatException>(() => handlers.HandleS2F15(SecsItem.L(SecsItem.U4(1))));
    }
}
