using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media;
using Common.Testing.Async;
using Common.Testing.Time;
using Common.Testing.Traits;
using Kable.Core;
using Kable.Localization;
using Kable.Observability;
using Kable.Protocol;
using Kable.UI.Avalonia.Converters;
using Kable.UI.Avalonia.Localization;
using Kable.UI.Avalonia.Models;
using Kable.UI.Avalonia.Services;
using Kable.UI.Avalonia.ViewModels;
using Shouldly;
using Xunit;

namespace Kable.UI.Avalonia.Tests;

[Trait(TestCategories.Category, TestCategories.UI)]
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
        var clock = TestClock.Create();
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

        vm.AllSettingParameters.ShouldHaveSingleItem();
        vm.FilteredSettingParameters.ShouldHaveSingleItem();

        vm.CommandSearchText = "NONEXISTENT";
        vm.FilteredSettingParameters.ShouldBeEmpty();
        vm.CommandSearchText = "TEMP";
        vm.FilteredSettingParameters.ShouldHaveSingleItem();

        string? sentPayload = null;
        vm.ManualSendRequested += payload =>
        {
            sentPayload = payload;
            return Task.CompletedTask;
        };

        await vm.ApplySettingAsync(vm.FilteredSettingParameters[0]);
        sentPayload.ShouldNotBeNull();
        sentPayload.ShouldContain("SET_TEMP=25.0");
        vm.FilteredSettingParameters[0].LastAckMessage.ShouldNotBeNull().ShouldStartWith("Applied");

        vm.ManualCommandText = "PING";
        await vm.SendManualCommandAsync();
        sentPayload.ShouldBe("PING");

        vm.OnPacketTrace(new PacketTraceRecord(
            clock.GetUtcNow().UtcDateTime, PacketDirection.Tx, TrafficKind.AperiodicCommand,
            "CMD", Encoding.ASCII.GetBytes("PING"), "PING", TimeSpan.FromMilliseconds(1.2), LogLevel.Information, "DEV1"));
        vm.OnPacketTrace(new PacketTraceRecord(
            clock.AdvanceAndGetUtcNow(TimeSpan.FromMilliseconds(10)).UtcDateTime, PacketDirection.Rx, TrafficKind.AperiodicCommand,
            "RSP", Encoding.ASCII.GetBytes("PONG"), "PONG", TimeSpan.FromMilliseconds(2.0), LogLevel.Information, "DEV2"));

        vm.FilterText = "PONG";
        vm.FilteredPackets.ShouldHaveSingleItem();
        vm.Packets.Count.ShouldBe(2);

        await vm.ExportToFileAsync();
        exportStub.CallCount.ShouldBe(1);

        vm.ClearLogs();
        vm.Packets.ShouldBeEmpty();
        vm.FilteredPackets.ShouldBeEmpty();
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
        var gotTwo = new AsyncTestSignal();
        terminal.TelemetryUpdated += (_, _, _) =>
        {
            if (Interlocked.Increment(ref emitted) >= 2)
            {
                gotTwo.Set();
            }
        };

        await using var sim = new VirtualDeviceSimulator(terminal, () => catalog, () => "DEV1", catalogDispatcher: null);
        sim.SpeedMultiplier = 2.0;
        sim.Start();
        sim.IsRunning.ShouldBeTrue();

        await gotTwo.WaitAsync(TimeSpan.FromSeconds(5));

        var sw = Stopwatch.StartNew();
        sim.Stop();
        sw.Stop();
        sim.IsRunning.ShouldBeFalse();
        sw.ElapsedMilliseconds.ShouldBeLessThan(250, $"Stop() blocked for {sw.ElapsedMilliseconds}ms");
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
                resolved.ShouldBe(key);
            }
            else
            {
                resolved.ShouldNotBe(key);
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
        profile.DeviceName.ShouldBe("Chemical_Pump_Ch1");
        LanguageOption.DefaultLanguages.ShouldNotBeEmpty();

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
        roundTripped.Id.ShouldBe("TEMP");
        roundTripped.IsPeriodic.ShouldBeTrue();

        var setting = new SettingParameterModel
        {
            Id = "TEMP_SP",
            DisplayName = "Target Temp",
            CommandPrefix = "SET_TEMP",
            Value = 45.0,
            ScaleFactor = 10.0
        };
        setting.RawValue.ShouldBe(450);
        setting.HexRawValue.ShouldBe("0x01C2");
        setting.BuildPayload().ShouldBe("SET_TEMP=45.0 RAW=0x01C2");

        string formatted = PacketLogFormatter.Format(
            [new PacketDisplayModel { SequenceNo = 1, Timestamp = "12:00:00.000", Direction = "TX ➡", DeviceId = "DEV1", Kind = "CMD", Length = 4, LatencyMs = "1.0 ms", AsciiPreview = "PING" }],
            "Test Header");
        formatted.ShouldContain("# Test Header");
        formatted.ShouldContain("PING");

        var brush = HexToBrushConverter.Instance.Convert("#34C759", typeof(IBrush), null, CultureInfo.InvariantCulture)
            .ShouldBeAssignableTo<IBrush>();
        brush.ShouldNotBeNull();
    }
}
