namespace Kable.Gem.Tests.Modeling;

using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Common.Testing.IO;
using Kable.Gem.Dialects;
using Kable.Gem.Modeling;
using Kable.Gem.Models;
using Common.Testing.Traits;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class GemModelYamlLoaderTests
{
    public static TheoryData<string, GemModelProfile, GemIdFormat, GemClockFormat, bool, bool, bool, bool> ProfileAndDialectMatrix()
    {
        var data = new TheoryData<string, GemModelProfile, GemIdFormat, GemClockFormat, bool, bool, bool, bool>();
        data.Add(
            """
            profile: Fab200mm
            modelName: TOOL-200
            deviceId: 12
            svids:
              - id: 100
                name: ChamberTemp
                format: F8
                units: C
                default: 25.5
            """,
            GemModelProfile.Fab200mm,
            GemIdFormat.U2,
            GemClockFormat.Format12,
            false,
            false,
            true,
            false);

        data.Add(
            """
            profile: Fab300mm
            modelName: TOOL-300
            dialect:
              IdFormat: Ascii
              ClockFormat: Format16
              S6F11RequireReply: false
              AutoInitiateS1F13: false
              StrictDeviceIdValidation: true
              EnableEnhancedRemoteCommands: true
              EnableFormattedRecipes: true
            svids:
              - id: VID_TEMP
                name: ChamberTemp
                format: F8
                units: C
            """,
            GemModelProfile.Fab300mm,
            GemIdFormat.Ascii,
            GemClockFormat.Format16,
            true,
            true,
            false,
            true);

        return data;
    }

    [Theory]
    [MemberData(nameof(ProfileAndDialectMatrix))]
    public void Load_ResolvesProfileAndDialectOverrides(
        string yaml,
        GemModelProfile expectedProfile,
        GemIdFormat expectedIdFormat,
        GemClockFormat expectedClockFormat,
        bool expectedEnhancedCmd,
        bool expectedFormattedRecipes,
        bool expectedS6F11Reply,
        bool expectedStrictDeviceId)
    {
        GemModelDocument doc = GemModelYamlLoader.Load(yaml);
        GemDialectOptions dialect = doc.ResolveDialect();

        doc.Profile.ShouldBe(expectedProfile);
        dialect.IdFormat.ShouldBe(expectedIdFormat);
        dialect.ClockFormat.ShouldBe(expectedClockFormat);
        dialect.EnableEnhancedRemoteCommands.ShouldBe(expectedEnhancedCmd);
        dialect.EnableFormattedRecipes.ShouldBe(expectedFormattedRecipes);
        dialect.S6F11RequireReply.ShouldBe(expectedS6F11Reply);
        dialect.StrictDeviceIdValidation.ShouldBe(expectedStrictDeviceId);

        GemModelValidationResult validation = GemModelValidator.Validate(doc);
        validation.IsValid.ShouldBeTrue();
        validation.Diagnostics.ShouldBeEmpty();
    }

    [Fact]
    public async Task Load_SupportsTextReaderStreamAndFileWithMapAndGem300Sections()
    {
        const string yaml = """
            profile: Fab300mm
            dialect:
              ReportDefinitionPolicy: Merge
            svids:
              - id: 70001
                name: WaferCount
                format: U4
                default: 0
            dvids:
              - id: 70002
                name: LotId
                format: A
                default: LOT-01
            ecids:
              - id: 70003
                name: CommTimeout
                format: U2
                units: s
                min: 1
                max: 120
                default: 10
            ceids:
              - id: 71001
                name: CarrierArrived
            reports:
              72001: [70001, 70002]
            eventLinks:
              71001: [72001]
            alarms:
              - id: 73001
                text: DoorOpen
                code: 5
                setEventId: 71001
            remoteCommands:
              - name: START
                description: Start lot
                parameters: [LOTID]
            roles:
              E30.EstablishCommTimeout: 70003
              E87.Event.CarrierArrived: 71001
            gem300:
              objectTypes:
                - typeName: Carrier
                  attributes: [CarrierID, SlotMap]
              loadPorts:
                - portId: LP1
                  portNumber: 1
                  capacity: 25
                  accessMode: Auto
              processModules:
                - moduleId: PM1
                  name: EtchChamber1
                  capacity: 1
            """;

        using var reader = new StringReader(yaml);
        GemModelDocument fromReader = GemModelYamlLoader.Load(reader);

        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(yaml));
        GemModelDocument fromStream = GemModelYamlLoader.Load(stream);
        stream.CanRead.ShouldBeTrue();

        using var tempScope = new TempDirectoryScope("kable-gem-model");
        string tempPath = tempScope.GetPath("model.yaml");
        {
            await File.WriteAllTextAsync(tempPath, yaml);
            GemModelDocument fromFile = GemModelYamlLoader.LoadFromFile(tempPath);
            GemModelDocument fromFileAsync = await GemModelYamlLoader.LoadFromFileAsync(tempPath);

            fromReader.ResolveDialect().ReportDefinitionPolicy.ShouldBe(GemReportDefinitionPolicy.Merge);
            fromStream.Reports.ShouldHaveSingleItem();
            fromStream.Reports[0].VariableIds.ShouldBe(new GemId[] { 70001u, 70002u });
            fromFile.EventLinks.ShouldHaveSingleItem();
            fromFile.Roles[GemSemanticRoles.E87.CarrierArrived].ShouldBe(new GemId(71001));
            fromFileAsync.Gem300.ShouldNotBeNull();
            fromFileAsync.Gem300!.ObjectTypes.ShouldHaveSingleItem();
            fromFileAsync.Gem300.LoadPorts.ShouldHaveSingleItem();
            fromFileAsync.Gem300.ProcessModules.ShouldHaveSingleItem();
            GemModelValidator.Validate(fromFileAsync).IsValid.ShouldBeTrue();
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \r\n  ")]
    [InlineData("- item1\n- item2")]
    [InlineData("unknownSection:\n  - id: 1")]
    [InlineData("svids:\n  - [unclosed")]
    [InlineData("svids:\n  - id: 1\n    name: BadFmt\n    format: NOT_A_FORMAT")]
    [InlineData("ecids:\n  - id: 1\n    name: BadVal\n    format: U2\n    default: 70000")]
    public void Load_ThrowsFormatExceptionOnInvalidYamlOrSchema(string invalidYaml)
    {
        Should.Throw<FormatException>(() => GemModelYamlLoader.Load(invalidYaml));
    }
}
