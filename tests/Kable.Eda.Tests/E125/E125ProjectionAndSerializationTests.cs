namespace Kable.Eda.Tests.E125;

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Kable.Eda.E125;
using Kable.Eda.Tests.TestHelpers;
using Kable.Gem;
using Kable.Gem.Modeling;
using Kable.Gem.Models;
using Kable.Hsms.Secs2;
using Xunit;

public sealed class E125ProjectionAndSerializationTests
{
    [Theory]
    [InlineData("xml")]
    [InlineData("json")]
    public void RoundTrip_XmlAndJson_PreservesFullEquipmentTree(string format)
    {
        E125EquipmentModel original = E125GemModelProjector.Project(CreateSampleDocument(), "EQ-CHAMBER-01");

        E125EquipmentModel roundTripped = format == "xml"
            ? E125ModelSerializer.FromXml(E125ModelSerializer.ToXml(original))
            : E125ModelSerializer.FromJson(E125ModelSerializer.ToJson(original));

        Assert.Equal(original.EquipmentId, roundTripped.EquipmentId);
        Assert.Equal(original.ModelName, roundTripped.ModelName);
        Assert.Equal(original.SoftwareRevision, roundTripped.SoftwareRevision);
        Assert.Equal(original.SchemaVersion, roundTripped.SchemaVersion);
        Assert.Equal(original.RootNode.Parameters, roundTripped.RootNode.Parameters);
        Assert.Equal(original.RootNode.Exceptions, roundTripped.RootNode.Exceptions);
        Assert.Equal(original.RootNode.Events.Count, roundTripped.RootNode.Events.Count);
        Assert.Equal(original.RootNode.Events[0].ParameterIds, roundTripped.RootNode.Events[0].ParameterIds);
        Assert.Equal(2, roundTripped.RootNode.Children.Count);
        Assert.Equal("LoadPort", roundTripped.RootNode.Children[0].TypeName);
        Assert.Equal("ProcessModule", roundTripped.RootNode.Children[1].TypeName);
        Assert.Equal("25", roundTripped.RootNode.Children[0].Attributes["Capacity"]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("<WrongRoot />")]
    [InlineData("<EquipmentModel ModelName=\"M\" SoftwareRevision=\"1\" />")]
    [InlineData(
        "<?xml version=\"1.0\"?><!DOCTYPE foo [<!ENTITY xxe SYSTEM \"file:///etc/passwd\">]>" +
        "<EquipmentModel EquipmentId=\"E\" ModelName=\"M\" SoftwareRevision=\"1\">" +
        "<ModuleNode NodeId=\"R\" Name=\"R\" TypeName=\"Equipment\" /></EquipmentModel>")]
    public void FromXml_InvalidOrDtdXml_ThrowsFormatOrArgumentException(string payload)
    {
        Exception ex = Record.Exception(() => E125ModelSerializer.FromXml(payload));
        Assert.True(ex is FormatException or ArgumentException, $"Unexpected exception type: {ex?.GetType().Name}");
    }

    [Theory]
    [InlineData(GemModelProfile.Fab200mm, "EQ-200")]
    [InlineData(GemModelProfile.Fab300mm, "EQ-300")]
    public void Project_GemModelDocument_MapsVariablesEventsExceptionsAndSubsystems(
        GemModelProfile profile,
        string equipmentId)
    {
        GemModelDocument doc = CreateSampleDocument() with { Profile = profile };

        E125EquipmentModel model = E125GemModelProjector.Project(doc, equipmentId);

        Assert.Equal(equipmentId, model.EquipmentId);
        Assert.Equal(profile.ToString(), model.RootNode.Attributes["GemProfile"]);

        E125ParameterDefinition sv = Assert.Single(model.RootNode.Parameters, p => p.Id == "3101");
        Assert.Equal(E125ParameterKind.StatusVariable, sv.Kind);
        Assert.Equal("LoadPortState", sv.Name);
        Assert.Equal("0", sv.DefaultValue);

        E125ParameterDefinition dv = Assert.Single(model.RootNode.Parameters, p => p.Id == "3102");
        Assert.Equal(E125ParameterKind.DataVariable, dv.Kind);
        Assert.Equal("mm", dv.Units);

        E125ParameterDefinition ec = Assert.Single(model.RootNode.Parameters, p => p.Id == "4001");
        Assert.Equal(E125ParameterKind.EquipmentConstant, ec.Kind);
        Assert.Equal("10", ec.MinValue);
        Assert.Equal("500", ec.MaxValue);

        E125EventDefinition ev = Assert.Single(model.RootNode.Events, e => e.Id == "5101");
        Assert.Equal(["3101", "3102"], ev.ParameterIds);

        E125ExceptionDefinition ex = Assert.Single(model.RootNode.Exceptions, a => a.Id == "9001");
        Assert.Equal(2, ex.SeverityCode);
        Assert.Equal("5101", ex.SetEventId);
    }

    [Fact]
    public async Task Project_LiveGemEngine_ReflectsRegisteredVariablesEventsAndAlarms()
    {
        await using var transport = new FakeGemTransport(deviceId: 10);
        GemModelDocument doc = CreateSampleDocument();
        await using var engine = new GemEngine(transport, doc.ToGemOptions());
        _ = GemModelApplier.Apply(doc, engine);

        E125EquipmentModel model = E125GemModelProjector.Project(engine, doc, "LIVE-EQ-10");

        Assert.Equal("LIVE-EQ-10", model.EquipmentId);
        Assert.Contains(model.RootNode.Parameters, p => p.Id == "3101" && p.Name == "LoadPortState");
        Assert.Contains(model.RootNode.Events, e => e.Id == "5101" && e.ParameterIds.Count == 2);
        Assert.Contains(model.RootNode.Exceptions, x => x.Id == "9001" && x.Message == "VacuumFault");
    }

    private static GemModelDocument CreateSampleDocument() => new()
    {
        Profile = GemModelProfile.Fab300mm,
        ModelName = "TOOL-A",
        SoftwareRevision = "4.2.0",
        DeviceId = 10,
        Svids =
        [
            new GemModelVariable(3101, "LoadPortState", SecsItemFormat.U1, DefaultValue: SecsItem.U1(0))
        ],
        Dvids =
        [
            new GemModelVariable(3102, "WaferThickness", SecsItemFormat.F8, Units: "mm", DefaultValue: SecsItem.F8(0.775))
        ],
        Ecids =
        [
            new GemModelEcid(4001, "ChamberPressureTarget", SecsItemFormat.U4, "mTorr", SecsItem.U4(100), SecsItem.U4(10), SecsItem.U4(500))
        ],
        Ceids =
        [
            new GemModelEvent(5101, "CarrierArrived")
        ],
        Reports =
        [
            new GemModelReport(101, [3101, 3102])
        ],
        EventLinks =
        [
            new GemModelEventLink(5101, [101])
        ],
        Alarms =
        [
            new GemModelAlarm(9001, "VacuumFault", Code: 2, SetEventId: 5101)
        ],
        Roles = new Dictionary<string, GemId>(StringComparer.Ordinal)
        {
            [GemSemanticRoles.E87.CarrierArrived] = 5101
        },
        Gem300 = new Gem300ModelMetadata
        {
            LoadPorts = [new Gem300LoadPortMetadata("LP1", PortNumber: 1, Capacity: 25, AccessMode: "Auto")],
            ProcessModules = [new Gem300ProcessModuleMetadata("PM1", Name: "EtchChamber", Capacity: 1)]
        }
    };
}
