namespace Kable.Gem.Tests.G1;

using System;
using Kable.Gem.Abstractions;
using Kable.Gem.Data;
using Kable.Gem.Models;
using Kable.Gem.States;
using Kable.Hsms.Secs2;
using Microsoft.Extensions.Time.Testing;
using Xunit;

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

        Assert.True(registry.TryGetValue(GemVariableRegistry.ClockSvid, out SecsItem? clockVal));
        Assert.Equal("2026121110203045", clockVal!.GetString());

        Assert.True(registry.TryGetValue(GemVariableRegistry.ControlStateSvid, out SecsItem? ctrlVal));
        Assert.Equal((byte)GemControlState.OnlineLocal, ctrlVal!.GetU1());

        Assert.True(registry.TryGetValue(GemVariableRegistry.PreviousControlStateSvid, out SecsItem? prevCtrlVal));
        Assert.Equal((byte)GemControlState.EquipmentOffline, prevCtrlVal!.GetU1());

        Assert.True(registry.TryGetValue(GemVariableRegistry.ProcessStateSvid, out SecsItem? procVal));
        Assert.Equal((byte)GemProcessState.Executing, procVal!.GetU1());

        Assert.True(registry.TryGetValue(GemVariableRegistry.PreviousProcessStateSvid, out SecsItem? prevProcVal));
        Assert.Equal((byte)GemProcessState.Init, prevProcVal!.GetU1());

        Assert.True(registry.TryGetValue(GemVariableRegistry.EstablishCommTimeoutEcid, out SecsItem? delayVal));
        Assert.Equal((ushort)15, delayVal!.GetU2());
    }

    [Fact]
    public void S1F3_SelectedAndAll_ReturnsValuesAndEmptyListForUnknown()
    {
        var (registry, handlers, _) = CreateContext();
        int counter = 10;
        registry.RegisterSvid(100, "DynamicCounter", SecsItemFormat.U4, () => SecsItem.U4((uint)++counter), "cnt");

        SecsItem s1f4Selected = handlers.HandleS1F3(SecsItem.L(SecsItem.U4(100), SecsItem.U4(999999)));
        Assert.Equal(SecsItemFormat.List, s1f4Selected.Format);
        Assert.Equal(2, s1f4Selected.Count);
        Assert.Equal((uint)11, s1f4Selected[0].GetU4());
        Assert.Equal(SecsItemFormat.List, s1f4Selected[1].Format);
        Assert.Equal(0, s1f4Selected[1].Count);

        SecsItem s1f4All = handlers.HandleS1F3(SecsItem.L());
        Assert.True(s1f4All.Count >= 8);
    }

    [Fact]
    public void S1F11_Namelist_ReturnsMetadataAndEmptyFieldsForUnknown()
    {
        var (registry, handlers, _) = CreateContext();
        registry.RegisterSvid(200, "Pressure", SecsItem.F8(1.5), "Torr");

        SecsItem s1f12 = handlers.HandleS1F11(SecsItem.L(SecsItem.U4(200), SecsItem.U4(88888)));
        Assert.Equal(2, s1f12.Count);

        Assert.Equal((uint)200, s1f12[0][0].GetU4());
        Assert.Equal("Pressure", s1f12[0][1].GetString());
        Assert.Equal("Torr", s1f12[0][2].GetString());

        Assert.Equal((uint)88888, s1f12[1][0].GetU4());
        Assert.Equal(string.Empty, s1f12[1][1].GetString());
        Assert.Equal(string.Empty, s1f12[1][2].GetString());

        SecsItem s1f12All = handlers.HandleS1F11(SecsItem.L());
        Assert.True(s1f12All.Count >= 8);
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
        Assert.Equal(2, s2f14.Count);
        Assert.Equal(25.0, s2f14[0].GetF8());
        Assert.Equal(0, s2f14[1].Count);

        SecsItem s2f30 = handlers.HandleS2F29(SecsItem.L(SecsItem.U4(500)));
        Assert.Single(s2f30.Items);
        SecsItem entry = s2f30[0];
        Assert.Equal((uint)500, entry[0].GetU4());
        Assert.Equal("TempSetpoint", entry[1].GetString());
        Assert.Equal(10.0, entry[2].GetF8());
        Assert.Equal(100.0, entry[3].GetF8());
        Assert.Equal(25.0, entry[4].GetF8());
        Assert.Equal("C", entry[5].GetString());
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
        Assert.Equal((byte)3, s2f16OutOfRange.GetBytes()[0]);
        Assert.Equal(TimeSpan.FromSeconds(15), sm.CommDelay);
        Assert.True(registry.TryGetValue(501, out SecsItem? v501));
        Assert.Equal((uint)50, v501!.GetU4());

        // Unknown ECID -> EAC 1, valid ECID not updated
        SecsItem s2f16Unknown = handlers.HandleS2F15(SecsItem.L(
            SecsItem.L(SecsItem.U4(501), SecsItem.U4(75)),
            SecsItem.L(SecsItem.U4(999999), SecsItem.U4(1))));
        Assert.Equal((byte)1, s2f16Unknown.GetBytes()[0]);
        Assert.True(registry.TryGetValue(501, out v501));
        Assert.Equal((uint)50, v501!.GetU4());

        // Valid update -> EAC 0, both updated and wired callback updates stateMachine
        SecsItem s2f16Ok = handlers.HandleS2F15(SecsItem.L(
            SecsItem.L(SecsItem.U4(GemVariableRegistry.EstablishCommTimeoutEcid), SecsItem.U2(45)),
            SecsItem.L(SecsItem.U4(501), SecsItem.U4(80))));
        Assert.Equal((byte)0, s2f16Ok.GetBytes()[0]);
        Assert.Equal(TimeSpan.FromSeconds(45), sm.CommDelay);
        Assert.True(registry.TryGetValue(501, out v501));
        Assert.Equal((uint)80, v501!.GetU4());
    }

    [Fact]
    public void MalformedBodies_ThrowFormatException()
    {
        var (_, handlers, _) = CreateContext();

        Assert.Throws<FormatException>(() => handlers.HandleS1F3(SecsItem.U4(1)));
        Assert.Throws<FormatException>(() => handlers.HandleS2F15(SecsItem.L(SecsItem.U4(1))));
    }
}
