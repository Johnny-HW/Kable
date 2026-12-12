using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media;
using Kable.Core;
using Kable.Localization;
using Kable.Observability;
using Kable.Protocol;
using Kable.UI.Avalonia.Converters;
using Kable.UI.Avalonia.Localization;
using Kable.UI.Avalonia.Models;
using Kable.UI.Avalonia.Services;
using Kable.UI.Avalonia.ViewModels;
using Xunit;

namespace Kable.UI.Avalonia.Tests;

public sealed class AvaloniaCommandAndSimulatorTests
{
    private sealed class StubExportService : IPacketLogExportService
    {
        public int CallCount { get; private set; }
        public string? LastTitle { get; private set; }

        public Task<string?> ExportPacketsWithDialogAsync(
            IEnumerable<PacketDisplayModel> packets,
            string dialogTitle,
            string defaultFilePrefix,
            string logHeaderTitle,
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            LastTitle = dialogTitle;
            return Task.FromResult<string?>("exported.log");
        }
    }

    [Fact]
    public async Task CommandConsole_LoadsPresets_Filters_SendsAndExports()
    {
        var exportStub = new StubExportService();
        var vm = new CommandConsoleViewModel(null, 100, exportStub);

        vm.LoadScheduledCommands(
        [
            new ScheduledCommandItem(
                new CommandDefinition("TEMP", "Chamber Temp", "SET_TEMP", string.Empty, "°C", 25.0, 0.0, 100.0, 0.5, 10.0),
                CommandExecutionMode.Aperiodic, 0, true),
            new ScheduledCommandItem(
                new CommandDefinition("POLL", "Polling", "GET_TEMP", string.Empty, "°C", 0.0),
                CommandExecutionMode.Periodic, 100, true)
        ]);

        Assert.Single(vm.AllSettingParameters);
        Assert.Single(vm.FilteredSettingParameters);

        vm.CommandSearchText = "NONEXISTENT";
        Assert.Empty(vm.FilteredSettingParameters);
        vm.CommandSearchText = "TEMP";
        Assert.Single(vm.FilteredSettingParameters);

        string? sentPayload = null;
        vm.ManualSendRequested += payload =>
        {
            sentPayload = payload;
            return Task.CompletedTask;
        };

        await vm.ApplySettingAsync(vm.FilteredSettingParameters[0]);
        Assert.NotNull(sentPayload);
        Assert.Contains("SET_TEMP=25.0", sentPayload, StringComparison.Ordinal);
        Assert.StartsWith("Applied", vm.FilteredSettingParameters[0].LastAckMessage, StringComparison.Ordinal);

        vm.ManualCommandText = "PING";
        await vm.SendManualCommandAsync();
        Assert.Equal("PING", sentPayload);

        vm.OnPacketTrace(new PacketTraceRecord(
            DateTime.UtcNow, PacketDirection.Tx, TrafficKind.AperiodicCommand,
            "CMD", Encoding.ASCII.GetBytes("PING"), "PING", TimeSpan.FromMilliseconds(1.2), LogLevel.Information, "DEV1"));
        vm.OnPacketTrace(new PacketTraceRecord(
            DateTime.UtcNow, PacketDirection.Rx, TrafficKind.AperiodicCommand,
            "RSP", Encoding.ASCII.GetBytes("PONG"), "PONG", TimeSpan.FromMilliseconds(2.0), LogLevel.Information, "DEV2"));

        vm.FilterText = "PONG";
        Assert.Single(vm.FilteredPackets);
        Assert.Equal(2, vm.Packets.Count);

        await vm.ExportToFileAsync();
        Assert.Equal(1, exportStub.CallCount);

        vm.ClearLogs();
        Assert.Empty(vm.Packets);
        Assert.Empty(vm.FilteredPackets);
    }

    [Fact]
    public async Task VirtualDeviceSimulator_AppliesSpeedMultiplier_AndStopsNonBlocking()
    {
        using var terminal = new CommTerminalViewModel();
        var catalog = new ObservableCollection<PacketCatalogItem>
        {
            new() { Id = "T1", Name = "Chamber Temp", Kind = TrafficKind.PeriodicTelemetry, IntervalMs = 100, Unit = "°C", SimulatedBaseValue = 25.0, IsEnabled = true }
        };

        int emitted = 0;
        var gotTwo = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        terminal.TelemetryUpdated += (_, _, _) =>
        {
            if (Interlocked.Increment(ref emitted) >= 2)
            {
                gotTwo.TrySetResult();
            }
        };

        await using var sim = new VirtualDeviceSimulator(terminal, () => catalog, () => "DEV1", catalogDispatcher: null);
        sim.SpeedMultiplier = 2.0;
        sim.Start();
        Assert.True(sim.IsRunning);

        await gotTwo.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var sw = Stopwatch.StartNew();
        sim.Stop();
        sw.Stop();
        Assert.False(sim.IsRunning);
        Assert.True(sw.ElapsedMilliseconds < 250, $"Stop() blocked for {sw.ElapsedMilliseconds}ms");
    }

    [Theory]
    [InlineData("Btn_Clear", false)]
    [InlineData("NonExistent_Key_12345", true)]
    public void TranslationManager_ResolvesKnownKeysAndFallsBackOnUnknown(string key, bool expectFallback)
    {
        var previous = KableLocalizer.Instance.CurrentCulture;
        try
        {
            TranslationManager.Instance.ChangeCulture(CultureInfo.GetCultureInfo("en-US"));
            string resolved = TranslationManager.Instance.Resolve(key);
            if (expectFallback)
            {
                Assert.Equal(key, resolved);
            }
            else
            {
                Assert.NotEqual(key, resolved);
            }
        }
        finally
        {
            KableLocalizer.Instance.SetCulture(previous);
        }
    }

    [Fact]
    public void ModelsAndConverters_RoundTripAndFormatCleanly()
    {
        var profile = new KableProfileModel();
        Assert.Equal("Chemical_Pump_Ch1", profile.DeviceName);
        Assert.NotEmpty(LanguageOption.DefaultLanguages);

        var catalogItem = new PacketCatalogItem
        {
            Id = "TEMP",
            Name = "Temp",
            Kind = TrafficKind.PeriodicTelemetry,
            CommandPayload = "GET_TEMP",
            ResponseTemplate = "25.0",
            IntervalMs = 200,
            Unit = "°C",
            SimulatedBaseValue = 25.0
        };
        var roundTripped = PacketCatalogItem.FromScheduledItem(catalogItem.ToScheduledItem());
        Assert.Equal("TEMP", roundTripped.Id);
        Assert.True(roundTripped.IsPeriodic);

        var setting = new SettingParameterModel
        {
            Id = "TEMP_SP",
            DisplayName = "Target Temp",
            CommandPrefix = "SET_TEMP",
            Value = 45.0,
            ScaleFactor = 10.0
        };
        Assert.Equal(450, setting.RawValue);
        Assert.Equal("0x01C2", setting.HexRawValue);
        Assert.Equal("SET_TEMP=45.0 RAW=0x01C2", setting.BuildPayload());

        string formatted = PacketLogFormatter.Format(
            [new PacketDisplayModel { SequenceNo = 1, Timestamp = "12:00:00.000", Direction = "TX ➡", DeviceId = "DEV1", Kind = "CMD", Length = 4, LatencyMs = "1.0 ms", AsciiPreview = "PING" }],
            "Test Header");
        Assert.Contains("# Test Header", formatted, StringComparison.Ordinal);
        Assert.Contains("PING", formatted, StringComparison.Ordinal);

        var brush = Assert.IsAssignableFrom<IBrush>(HexToBrushConverter.Instance.Convert("#34C759", typeof(IBrush), null, CultureInfo.InvariantCulture));
        Assert.NotNull(brush);
    }
}
