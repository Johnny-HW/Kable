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
using Xunit;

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
        Assert.True(File.Exists(templatePath), $"Template not found at {templatePath}");

        GemModelDocument doc = await GemModelYamlLoader.LoadFromFileAsync(templatePath);
        GemModelValidationResult validation = GemModelValidator.Validate(doc);

        Assert.True(validation.IsValid, string.Join("; ", validation.Diagnostics));
        Assert.Empty(validation.Diagnostics);
        Assert.Equal(expectedProfile, doc.Profile);

        GemOptions options = GemModelApplier.CreateOptions(doc);
        options.RegisterDevelopmentDefaults = true;
        await using var transport = new NullTemplateTransport(options.DeviceId);
        await using var engine = new GemEngine(transport, options);

        GemModelApplyResult applied = GemModelApplier.Apply(doc, engine);
        Assert.Equal(expectedIdFormat, engine.Options.Dialect.IdFormat);
        Assert.Equal(expectedClockFormat, engine.Clock.ClockFormat);
        Assert.Equal(expectedClockLength, engine.Clock.FormatTime().Length);
        Assert.Equal(expectedGem300, engine.Options.Dialect.EnableGem300);
        Assert.True(applied.VariableCount > 0);
        Assert.True(applied.EventCount > 0);
        Assert.True(applied.RoleBindingCount > 0);

        engine.State.EnableComm();
        engine.State.OnTransportSelected();
        engine.State.EstablishComm();
        engine.State.GoRemote();
        Assert.True(await engine.TriggerEventAsync(new GemId(triggerCeid)));
        Assert.Equal(1, transport.SentCount);
    }

    [Fact]
    public void GemModelJsonSchema_IsValidDraft202012WithAllRootKeys()
    {
        string repoRoot = FindRepoRoot();
        string schemaPath = Path.Combine(repoRoot, "schemas", "gem-model.schema.json");
        Assert.True(File.Exists(schemaPath), $"Schema not found at {schemaPath}");

        using JsonDocument json = JsonDocument.Parse(File.ReadAllText(schemaPath));
        JsonElement root = json.RootElement;

        Assert.Equal("https://json-schema.org/draft/2020-12/schema", root.GetProperty("$schema").GetString());
        Assert.Equal("object", root.GetProperty("type").GetString());

        JsonElement props = root.GetProperty("properties");
        string[] expectedKeys =
        [
            "profile", "modelName", "softwareRevision", "deviceId", "dialect",
            "svids", "dvids", "ecids", "ceids", "reports", "eventLinks",
            "alarms", "remoteCommands", "roles", "gem300"
        ];

        foreach (string key in expectedKeys)
        {
            Assert.True(props.TryGetProperty(key, out _), $"Missing schema property '{key}'.");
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
