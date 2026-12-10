namespace Kable.Gem.Tests.Modeling;

using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Kable.Gem.Dialects;
using Kable.Gem.Modeling;
using Kable.Gem.Models;
using Xunit;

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

        Assert.Equal(expectedProfile, doc.Profile);
        Assert.Equal(expectedIdFormat, dialect.IdFormat);
        Assert.Equal(expectedClockFormat, dialect.ClockFormat);
        Assert.Equal(expectedEnhancedCmd, dialect.EnableEnhancedRemoteCommands);
        Assert.Equal(expectedFormattedRecipes, dialect.EnableFormattedRecipes);
        Assert.Equal(expectedS6F11Reply, dialect.S6F11RequireReply);
        Assert.Equal(expectedStrictDeviceId, dialect.StrictDeviceIdValidation);

        GemModelValidationResult validation = GemModelValidator.Validate(doc);
        Assert.True(validation.IsValid);
        Assert.Empty(validation.Diagnostics);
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
        Assert.True(stream.CanRead);

        string tempPath = Path.Combine(Path.GetTempPath(), $"kable-gem-model-{Guid.NewGuid():N}.yaml");
        try
        {
            await File.WriteAllTextAsync(tempPath, yaml);
            GemModelDocument fromFile = GemModelYamlLoader.LoadFromFile(tempPath);
            GemModelDocument fromFileAsync = await GemModelYamlLoader.LoadFromFileAsync(tempPath);

            Assert.Equal(GemReportDefinitionPolicy.Merge, fromReader.ResolveDialect().ReportDefinitionPolicy);
            Assert.Single(fromStream.Reports);
            Assert.Equal<GemId>([70001u, 70002u], fromStream.Reports[0].VariableIds);
            Assert.Single(fromFile.EventLinks);
            Assert.Equal(new GemId(71001), fromFile.Roles[GemSemanticRoles.E87.CarrierArrived]);
            Assert.NotNull(fromFileAsync.Gem300);
            Assert.Single(fromFileAsync.Gem300!.ObjectTypes);
            Assert.Single(fromFileAsync.Gem300.LoadPorts);
            Assert.Single(fromFileAsync.Gem300.ProcessModules);
            Assert.True(GemModelValidator.Validate(fromFileAsync).IsValid);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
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
        Assert.Throws<FormatException>(() => GemModelYamlLoader.Load(invalidYaml));
    }
}
