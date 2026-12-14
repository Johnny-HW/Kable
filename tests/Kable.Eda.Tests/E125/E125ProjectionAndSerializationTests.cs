namespace Kable.Eda.Tests.E125;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Common.Testing.Traits;
using Kable.Eda.E125;
using Kable.Eda.Tests.TestHelpers;
using Kable.Gem;
using Kable.Gem.Modeling;
using Kable.Gem.Models;
using Kable.Hsms.Secs2;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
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

        roundTripped.EquipmentId.ShouldBe(original.EquipmentId);
        roundTripped.ModelName.ShouldBe(original.ModelName);
        roundTripped.SoftwareRevision.ShouldBe(original.SoftwareRevision);
        roundTripped.SchemaVersion.ShouldBe(original.SchemaVersion);
        roundTripped.RootNode.Parameters.ShouldBe(original.RootNode.Parameters);
        roundTripped.RootNode.Exceptions.ShouldBe(original.RootNode.Exceptions);
        roundTripped.RootNode.Events.Count.ShouldBe(original.RootNode.Events.Count);
        roundTripped.RootNode.Events[0].ParameterIds.ShouldBe(original.RootNode.Events[0].ParameterIds);
        roundTripped.RootNode.Children.Count.ShouldBe(2);
        roundTripped.RootNode.Children[0].TypeName.ShouldBe("LoadPort");
        roundTripped.RootNode.Children[1].TypeName.ShouldBe("ProcessModule");
        roundTripped.RootNode.Children[0].Attributes["Capacity"].ShouldBe("25");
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
        Exception ex = Should.Throw<Exception>(() => E125ModelSerializer.FromXml(payload));
        (ex is FormatException or ArgumentException).ShouldBeTrue($"Unexpected exception type: {ex.GetType().Name}");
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

        model.EquipmentId.ShouldBe(equipmentId);
        model.RootNode.Attributes["GemProfile"].ShouldBe(profile.ToString());

        E125ParameterDefinition sv = model.RootNode.Parameters.Where(p => p.Id == "3101").ShouldHaveSingleItem();
        sv.Kind.ShouldBe(E125ParameterKind.StatusVariable);
        sv.Name.ShouldBe("LoadPortState");
        sv.DefaultValue.ShouldBe("0");

        E125ParameterDefinition dv = model.RootNode.Parameters.Where(p => p.Id == "3102").ShouldHaveSingleItem();
        dv.Kind.ShouldBe(E125ParameterKind.DataVariable);
        dv.Units.ShouldBe("mm");

        E125ParameterDefinition ec = model.RootNode.Parameters.Where(p => p.Id == "4001").ShouldHaveSingleItem();
        ec.Kind.ShouldBe(E125ParameterKind.EquipmentConstant);
        ec.MinValue.ShouldBe("10");
        ec.MaxValue.ShouldBe("500");

        E125EventDefinition ev = model.RootNode.Events.Where(e => e.Id == "5101").ShouldHaveSingleItem();
        ev.ParameterIds.ShouldBe(["3101", "3102"]);

        E125ExceptionDefinition ex = model.RootNode.Exceptions.Where(a => a.Id == "9001").ShouldHaveSingleItem();
        ex.SeverityCode.ShouldBe(2);
        ex.SetEventId.ShouldBe("5101");
    }

    [Fact]
    public async Task Project_LiveGemEngine_ReflectsRegisteredVariablesEventsAndAlarms()
    {
        await using var transport = new FakeGemTransport(deviceId: 10);
        GemModelDocument doc = CreateSampleDocument();
        await using var engine = new GemEngine(transport, doc.ToGemOptions());
        _ = GemModelApplier.Apply(doc, engine);

        E125EquipmentModel model = E125GemModelProjector.Project(engine, doc, "LIVE-EQ-10");

        model.EquipmentId.ShouldBe("LIVE-EQ-10");
        model.RootNode.Parameters.ShouldContain(p => p.Id == "3101" && p.Name == "LoadPortState");
        model.RootNode.Events.ShouldContain(e => e.Id == "5101" && e.ParameterIds.Count == 2);
        model.RootNode.Exceptions.ShouldContain(x => x.Id == "9001" && x.Message == "VacuumFault");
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
