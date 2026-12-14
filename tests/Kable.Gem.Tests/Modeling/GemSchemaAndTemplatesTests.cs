namespace Kable.Gem.Tests.Modeling;

using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Abstractions;
using Kable.Gem.Dialects;
using Kable.Gem.Modeling;
using Kable.Gem.Models;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;
using Common.Testing.Traits;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.Unit)]
public sealed class GemSchemaAndTemplatesTests
{
    [Theory]
    [InlineData("fab200mm.gem-model.yaml", GemModelProfile.Fab200mm, GemIdFormat.U2, GemClockFormat.Format12, 12, false, 510u)]
    [InlineData("fab300mm.gem-model.yaml", GemModelProfile.Fab300mm, GemIdFormat.U4, GemClockFormat.Format16, 16, true, 71101u)]
    public async Task ReferenceTemplates_LoadValidateAndApplyToGemEngine(
        string templateFileName,
        GemModelProfile expectedProfile,
        GemIdFormat expectedIdFormat,
        GemClockFormat expectedClockFormat,
        int expectedClockLength,
        bool expectedGem300,
        uint triggerCeid)
    {
        string repoRoot = FindRepoRoot();
        string templatePath = Path.Combine(repoRoot, "schemas", "templates", templateFileName);
        File.Exists(templatePath).ShouldBeTrue($"Template not found at {templatePath}");

        GemModelDocument doc = await GemModelYamlLoader.LoadFromFileAsync(templatePath);
        GemModelValidationResult validation = GemModelValidator.Validate(doc);

        validation.IsValid.ShouldBeTrue(string.Join("; ", validation.Diagnostics));
        validation.Diagnostics.ShouldBeEmpty();
        doc.Profile.ShouldBe(expectedProfile);

        GemOptions options = GemModelApplier.CreateOptions(doc);
        options.RegisterDevelopmentDefaults = true;
        await using var transport = new NullTemplateTransport(options.DeviceId);
        await using var engine = new GemEngine(transport, options);

        GemModelApplyResult applied = GemModelApplier.Apply(doc, engine);
        engine.Options.Dialect.IdFormat.ShouldBe(expectedIdFormat);
        engine.Clock.ClockFormat.ShouldBe(expectedClockFormat);
        engine.Clock.FormatTime().Length.ShouldBe(expectedClockLength);
        engine.Options.Dialect.EnableGem300.ShouldBe(expectedGem300);
        (applied.VariableCount > 0).ShouldBeTrue();
        (applied.EventCount > 0).ShouldBeTrue();
        (applied.RoleBindingCount > 0).ShouldBeTrue();

        engine.State.EnableComm();
        engine.State.OnTransportSelected();
        engine.State.EstablishComm();
        engine.State.GoRemote();
        (await engine.TriggerEventAsync(new GemId(triggerCeid))).ShouldBeTrue();
        transport.SentCount.ShouldBe(1);
    }

    [Fact]
    public void GemModelJsonSchema_IsValidDraft202012WithAllRootKeys()
    {
        string repoRoot = FindRepoRoot();
        string schemaPath = Path.Combine(repoRoot, "schemas", "gem-model.schema.json");
        File.Exists(schemaPath).ShouldBeTrue($"Schema not found at {schemaPath}");

        using JsonDocument json = JsonDocument.Parse(File.ReadAllText(schemaPath));
        JsonElement root = json.RootElement;

        root.GetProperty("$schema").GetString().ShouldBe("https://json-schema.org/draft/2020-12/schema");
        root.GetProperty("type").GetString().ShouldBe("object");

        JsonElement props = root.GetProperty("properties");
        string[] expectedKeys =
        [
            "profile", "modelName", "softwareRevision", "deviceId", "dialect",
            "svids", "dvids", "ecids", "ceids", "reports", "eventLinks",
            "alarms", "remoteCommands", "roles", "gem300"
        ];

        foreach (string key in expectedKeys)
        {
            (props.TryGetProperty(key, out _)).ShouldBeTrue($"Missing schema property '{key}'.");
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

    private sealed class NullTemplateTransport(ushort deviceId) : IGemTransport
    {
        public bool IsSelected => true;
        public ushort DeviceId => deviceId;
        public int SentCount { get; private set; }

        public event EventHandler<HsmsMessage>? PrimaryMessageReceived
        {
            add { }
            remove { }
        }

        public event EventHandler<bool>? SelectedChanged
        {
            add { }
            remove { }
        }

        public Task StartAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task StopAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task<HsmsMessage?> SendPrimaryAsync(
            byte stream,
            byte function,
            SecsItem? body = null,
            bool replyExpected = true,
            CancellationToken ct = default)
        {
            SentCount++;
            return Task.FromResult<HsmsMessage?>(null);
        }

        public Task ReplyAsync(HsmsMessage primary, SecsItem? body = null, CancellationToken ct = default) => Task.CompletedTask;
        public Task SendS9ErrorAsync(HsmsMessage offending, byte s9Function, CancellationToken ct = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
