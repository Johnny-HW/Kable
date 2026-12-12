namespace Kable.Gem.Tests.Legacy;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Abstractions;
using Kable.Gem.Commands;
using Kable.Gem.Data;
using Kable.Gem.Diagnostics;
using Kable.Gem.Dialects;
using Kable.Gem.Events;
using Kable.Gem.Modeling;
using Kable.Gem.Models;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;
using Xunit;

public sealed class GemLegacyDialectAndDataIdTests
{
    public static TheoryData<SecsItem, uint> NumericDataIdMatrix() => new()
    {
        { SecsItem.U1(1), 1u },
        { SecsItem.U2(258), 258u },
        { SecsItem.U4(70_000), 70_000u },
        { SecsItem.U8(999), 999u },
        { SecsItem.I1(12), 12u },
        { SecsItem.I2(32_000), 32_000u },
        { SecsItem.I4(123_456), 123_456u },
        { SecsItem.I8(654_321), 654_321u },
        { SecsItem.A("42"), 42u }
    };

    public static TheoryData<SecsItem?> InvalidDataIdMatrix() => new()
    {
        null,
        SecsItem.A(string.Empty),
        SecsItem.I4(-1),
        SecsItem.U8(ulong.MaxValue),
        SecsItem.L(),
        SecsItem.B(0x01)
    };

    [Theory]
    [InlineData(0u, GemIdFormat.U1, SecsItemFormat.U1)]
    [InlineData(255u, GemIdFormat.U1, SecsItemFormat.U1)]
    [InlineData(0u, GemIdFormat.I2, SecsItemFormat.I2)]
    [InlineData(32_767u, GemIdFormat.I2, SecsItemFormat.I2)]
    [InlineData(0u, GemIdFormat.I4, SecsItemFormat.I4)]
    [InlineData(2_147_483_647u, GemIdFormat.I4, SecsItemFormat.I4)]
    [InlineData(65_535u, GemIdFormat.U2, SecsItemFormat.U2)]
    [InlineData(70_000u, GemIdFormat.U4, SecsItemFormat.U4)]
    [InlineData(4200u, GemIdFormat.Ascii, SecsItemFormat.Ascii)]
    public void GemIdCodec_EncodeAndDecode_SupportsLegacyAndStandardFormats(
        uint rawId,
        GemIdFormat format,
        SecsItemFormat expectedWireFormat)
    {
        var id = new GemId(rawId);
        SecsItem encoded = GemIdCodec.Encode(id, format);

        Assert.Equal(expectedWireFormat, encoded.Format);
        GemId decoded = GemIdCodec.Decode(encoded);
        if (format == GemIdFormat.Ascii)
        {
            Assert.False(decoded.IsNumeric);
            Assert.Equal(rawId.ToString(System.Globalization.CultureInfo.InvariantCulture), decoded.Text);
        }
        else
        {
            Assert.Equal(id, decoded);
        }
    }

    [Theory]
    [InlineData(256u, GemIdFormat.U1)]
    [InlineData(32_768u, GemIdFormat.I2)]
    [InlineData(65_536u, GemIdFormat.U2)]
    [InlineData(2_147_483_648u, GemIdFormat.I4)]
    public void GemIdCodec_Encode_ThrowsOverflowWhenOutOfRange(uint rawId, GemIdFormat format)
        => Assert.Throws<OverflowException>(() => GemIdCodec.Encode(new GemId(rawId), format));

    [Theory]
    [InlineData("U1", "255", true, null)]
    [InlineData("U1", "256", false, "GEM_MODEL_ID_OVERFLOW")]
    [InlineData("U1", "VID_ABC", false, "GEM_MODEL_ID_FORMAT")]
    [InlineData("I2", "32767", true, null)]
    [InlineData("I2", "32768", false, "GEM_MODEL_ID_OVERFLOW")]
    [InlineData("I2", "VID_ABC", false, "GEM_MODEL_ID_FORMAT")]
    [InlineData("I4", "2147483647", true, null)]
    [InlineData("I4", "2147483648", false, "GEM_MODEL_ID_OVERFLOW")]
    [InlineData("I4", "VID_ABC", false, "GEM_MODEL_ID_FORMAT")]
    public void GemModelValidator_ValidateIdFormat_EnforcesLegacyNumericBounds(
        string idFormat,
        string rawId,
        bool expectedValid,
        string? expectedCode)
    {
        string yaml = $"""
            profile: Fab200mmLegacy
            dialect:
              idFormat: {idFormat}
            svids:
              - id: {rawId}
                name: Sensor
                format: F8
            """;

        GemModelDocument doc = GemModelYamlLoader.Load(yaml);
        GemModelValidationResult result = GemModelValidator.Validate(doc);

        Assert.Equal(expectedValid, result.IsValid);
        if (expectedCode is not null)
        {
            Assert.Contains(result.Diagnostics, d => string.Equals(d.Code, expectedCode, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task Fab200mmLegacy_PresetTemplateAndSchema_AreValidAndIsolated()
    {
        GemOptions preset = GemFabProfiles.Fab200mmLegacy();
        Assert.Equal(GemIdFormat.U2, preset.Dialect.IdFormat);
        Assert.Equal(GemClockFormat.Format12, preset.Dialect.ClockFormat);
        Assert.True(preset.Dialect.EnableLegacyMessages);
        Assert.False(preset.Dialect.EnableGem300);
        Assert.False(preset.Dialect.EnableFormattedRecipes);
        Assert.False(preset.Dialect.EnableEnhancedRemoteCommands);
        Assert.False(preset.Dialect.EnableFdcTrace);

        var defaultDialect = new GemDialectOptions();
        Assert.False(defaultDialect.EnableLegacyMessages);
        GemDialectOptions snap = defaultDialect.Snapshot();
        defaultDialect.EnableLegacyMessages = true;
        Assert.False(snap.EnableLegacyMessages);

        string repoRoot = FindRepoRoot();
        string templatePath = Path.Combine(repoRoot, "schemas", "templates", "fab200mm-legacy.gem-model.yaml");
        GemModelDocument doc = await GemModelYamlLoader.LoadFromFileAsync(templatePath);
        GemModelValidationResult validation = GemModelValidator.Validate(doc);

        Assert.Equal(GemModelProfile.Fab200mmLegacy, doc.Profile);
        Assert.True(validation.IsValid, string.Join("; ", validation.Diagnostics));
        GemOptions appliedOpts = GemModelApplier.CreateOptions(doc);
        Assert.True(appliedOpts.Dialect.EnableLegacyMessages);
        Assert.False(appliedOpts.Dialect.EnableGem300);

        string schemaPath = Path.Combine(repoRoot, "schemas", "gem-model.schema.json");
        using JsonDocument json = JsonDocument.Parse(await File.ReadAllTextAsync(schemaPath));
        JsonElement root = json.RootElement;
        string[] profiles = [.. root.GetProperty("properties").GetProperty("profile").GetProperty("enum").EnumerateArray().Select(e => e.GetString()!)];
        Assert.Contains("Fab200mmLegacy", profiles);

        JsonElement dialectProps = root.GetProperty("$defs").GetProperty("dialectOverride").GetProperty("properties");
        Assert.True(dialectProps.TryGetProperty("enableLegacyMessages", out _));
        string[] idFormats = [.. dialectProps.GetProperty("idFormat").GetProperty("enum").EnumerateArray().Select(e => e.GetString()!)];
        Assert.Contains("U1", idFormats);
        Assert.Contains("I2", idFormats);
        Assert.Contains("I4", idFormats);
    }

    [Theory]
    [MemberData(nameof(NumericDataIdMatrix))]
    public async Task TolerantDataId_AcceptsNumericAndNumericAsciiAcrossS2Handlers(SecsItem dataIdItem, uint expectedDataId)
    {
        var vars = new GemVariableRegistry();
        vars.RegisterSvid(10, "Temp", SecsItem.F8(25.0));
        var events = new GemEventManager(vars);
        events.RegisterEvent(new GemEventDefinition(100, "Started"));
        var eventHandlers = new GemEventHandlers(events);

        uint capturedS2F39DataId = 0;
        var diag = new GemDiagnosticHandlers
        {
            MultiBlockPolicy = (id, _) =>
            {
                capturedS2F39DataId = id;
                return GemMultiBlockGrant.Ok;
            }
        };

        var router = new GemRemoteCommandRouter();
        router.RegisterHandler("START", (_, _) => Task.FromResult(new GemRemoteCommandResult(GemHcack.Acknowledge)));

        GemId decoded = GemVariableHandlers.ReadDataIdOrThrow(dataIdItem, "Test DATAID");
        Assert.Equal(expectedDataId, decoded.IsNumeric ? decoded.NumericValue : uint.Parse(decoded.Text!, System.Globalization.CultureInfo.InvariantCulture));

        SecsItem s2f34 = eventHandlers.HandleS2F33(SecsItem.L(dataIdItem, SecsItem.L(SecsItem.L(SecsItem.U4(20), SecsItem.L(SecsItem.U4(10))))));
        Assert.Equal((byte)0, s2f34.GetBytes()[0]);

        SecsItem s2f36 = eventHandlers.HandleS2F35(SecsItem.L(dataIdItem, SecsItem.L(SecsItem.L(SecsItem.U4(100), SecsItem.L(SecsItem.U4(20))))));
        Assert.Equal((byte)0, s2f36.GetBytes()[0]);

        SecsItem s2f40 = diag.HandleS2F39(SecsItem.L(dataIdItem, SecsItem.U4(128)));
        Assert.Equal((byte)GemMultiBlockGrant.Ok, s2f40.GetBytes()[0]);
        Assert.Equal(expectedDataId, capturedS2F39DataId);

        SecsItem s2f50 = await router.HandleS2F49Async(SecsItem.L(dataIdItem, SecsItem.A("OBJ"), SecsItem.A("START"), SecsItem.L()));
        Assert.Equal((byte)GemHcack.Acknowledge, s2f50[0].GetBytes()[0]);
    }

    [Fact]
    public async Task TolerantDataId_AcceptsSymbolicAsciiInS2F33S2F35AndS2F49()
    {
        SecsItem asciiDataId = SecsItem.A("BATCH_001");
        var vars = new GemVariableRegistry();
        vars.RegisterSvid(10, "Temp", SecsItem.F8(25.0));
        var events = new GemEventManager(vars);
        events.RegisterEvent(new GemEventDefinition(100, "Started"));
        var eventHandlers = new GemEventHandlers(events);
        var router = new GemRemoteCommandRouter();
        router.RegisterHandler("GO", (_, _) => Task.FromResult(new GemRemoteCommandResult(GemHcack.Acknowledge)));

        Assert.Equal(new GemId("BATCH_001"), GemVariableHandlers.ReadDataIdOrThrow(asciiDataId, "DATAID"));

        SecsItem s2f34 = eventHandlers.HandleS2F33(
            SecsItem.L(asciiDataId, SecsItem.L(SecsItem.L(SecsItem.U4(20), SecsItem.L(SecsItem.U4(10))))));
        Assert.Equal((byte)0, s2f34.GetBytes()[0]);

        SecsItem s2f36 = eventHandlers.HandleS2F35(
            SecsItem.L(asciiDataId, SecsItem.L(SecsItem.L(SecsItem.U4(100), SecsItem.L(SecsItem.U4(20))))));
        Assert.Equal((byte)0, s2f36.GetBytes()[0]);
        SecsItem s2f50 = await router.HandleS2F49Async(SecsItem.L(asciiDataId, SecsItem.A("OBJ"), SecsItem.A("GO"), SecsItem.L()));
        Assert.Equal((byte)GemHcack.Acknowledge, s2f50[0].GetBytes()[0]);
    }

    [Theory]
    [MemberData(nameof(InvalidDataIdMatrix))]
    public async Task TolerantDataId_RejectsInvalidItems(SecsItem? badItem)
    {
        var events = new GemEventHandlers(new GemEventManager(new GemVariableRegistry()));
        var router = new GemRemoteCommandRouter();
        var diag = new GemDiagnosticHandlers();

        Assert.Throws<FormatException>(() => GemVariableHandlers.ReadDataIdOrThrow(badItem, "DATAID"));
        if (badItem is not null)
        {
            Assert.Throws<FormatException>(() => events.HandleS2F33(SecsItem.L(badItem, SecsItem.L())));
            Assert.Throws<FormatException>(() => events.HandleS2F35(SecsItem.L(badItem, SecsItem.L())));
            await Assert.ThrowsAsync<FormatException>(() => router.HandleS2F49Async(SecsItem.L(badItem, SecsItem.A("O"), SecsItem.A("C"), SecsItem.L())));

            if (badItem.Count == 1 && badItem.Format is SecsItemFormat.I4 or SecsItemFormat.U8)
            {
                SecsItem grant = diag.HandleS2F39(SecsItem.L(badItem, SecsItem.U4(64)));
                Assert.Equal((byte)GemMultiBlockGrant.InvalidDataId, grant.GetBytes()[0]);
            }
            else
            {
                Assert.Throws<FormatException>(() => diag.HandleS2F39(SecsItem.L(badItem, SecsItem.U4(64))));
            }
        }
    }

    private static string FindRepoRoot()
    {
        string? dir = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(dir))
        {
            if (Directory.Exists(Path.Combine(dir, "schemas")))
            {
                return dir;
            }

            dir = Directory.GetParent(dir)?.FullName;
        }

        throw new DirectoryNotFoundException("Could not locate repository 'schemas' directory.");
    }
}
