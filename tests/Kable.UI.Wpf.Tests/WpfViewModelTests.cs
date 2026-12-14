namespace Kable.UI.Wpf.Tests;

using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Common.Testing.Async;
using Common.Testing.Time;
using Common.Testing.Traits;
using Kable.ConfigStudio.ViewModels;
using Kable.Core;
using Kable.Localization;
using Kable.Observability;
using Kable.UI.Wpf.Controls;
using Kable.UI.Wpf.Localization;
using Kable.UI.Wpf.Models;
using Kable.UI.Wpf.Services;
using Kable.UI.Wpf.ViewModels;
using Shouldly;
using Xunit;

[Trait(TestCategories.Category, TestCategories.UI)]
public sealed class WpfViewModelTests
{
    [Fact]
    public void CommTerminal_PeriodicTelemetry_LogsOnceAndPropagatesUnit()
    {
        var clock = TestClock.Create();
        StaTestHelper.Run(dispatcher =>
        {
            using var terminal = new CommTerminalViewModel(dispatcher);
            string? capturedTag = null;
            string? capturedVal = null;
            string? capturedUnit = null;
            terminal.TelemetryUpdated += (tag, val, unit) =>
            {
                capturedTag = tag;
                capturedVal = val;
                capturedUnit = unit;
            };

            var raw = Encoding.UTF8.GetBytes("Chamber Temperature: 24.8 °C");
            terminal.OnPacketTrace(new PacketTraceRecord(
                clock.GetUtcNow().UtcDateTime, PacketDirection.Rx, TrafficKind.PeriodicTelemetry,
                "Chamber Temperature", raw, "24.8", TimeSpan.FromMilliseconds(2), LogLevel.Information, "DEV1"));

            terminal.TelemetryStream.RawLogStream.FlushPending();
            StaTestHelper.DrainDispatcher(dispatcher);

            terminal.TelemetryStream.RawLogStream.Packets.ShouldHaveSingleItem();
            terminal.TelemetryStream.TelemetryItems.ShouldHaveSingleItem();
            terminal.TelemetryStream.TelemetryItems[0].Unit.ShouldBe("°C");
            capturedTag.ShouldBe("Chamber Temperature");
            capturedVal.ShouldBe("24.8");
            capturedUnit.ShouldBe("°C");
        });
    }

    [Theory]
    [InlineData("Pressure", 1, "Line Pressure")]
    [InlineData("kPa", 1, "Line Pressure")]
    [InlineData("", 2, null)]
    [InlineData("NONEXISTENT", 0, null)]
    public void TelemetryStream_FilterTextFiltersView_AccordingToQuery(string filterText, int expectedCount, string? expectedFirstParam)
    {
        var clock = TestClock.Create();
        StaTestHelper.Run(dispatcher =>
        {
            using var vm = new TelemetryStreamViewModel(dispatcher);
            vm.OnPacketTrace(new PacketTraceRecord(
                clock.GetUtcNow().UtcDateTime, PacketDirection.Rx, TrafficKind.PeriodicTelemetry,
                "Chamber Temperature", Encoding.UTF8.GetBytes("Chamber Temperature: 24.8 °C"), "24.8", TimeSpan.Zero, LogLevel.Information, "DEV1"));
            vm.OnPacketTrace(new PacketTraceRecord(
                clock.AdvanceAndGetUtcNow(TimeSpan.FromMilliseconds(10)).UtcDateTime, PacketDirection.Rx, TrafficKind.PeriodicTelemetry,
                "Line Pressure", Encoding.UTF8.GetBytes("Line Pressure: 101.3 kPa"), "101.3", TimeSpan.Zero, LogLevel.Information, "DEV1"));

            vm.FilterText = filterText;
            var filtered = vm.TelemetryView.Cast<TelemetryItemModel>().ToList();
            filtered.Count.ShouldBe(expectedCount);
            if (expectedFirstParam is not null)
            {
                filtered[0].ParameterName.ShouldBe(expectedFirstParam);
            }
        });
    }

    [Fact]
    public void TelemetryStream_ClearDropsStaleQueuedAdd()
    {
        var timestamp = TestClock.Create().GetUtcNow().UtcDateTime;
        StaTestHelper.Run(dispatcher =>
        {
            using var vm = new TelemetryStreamViewModel(dispatcher);
            // Enqueue from background thread then immediately ClearTelemetry before dispatcher pumps.
            var bg = new Thread(() => vm.OnPacketTrace(new PacketTraceRecord(
                timestamp, PacketDirection.Rx, TrafficKind.PeriodicTelemetry,
                "Flow Rate", Encoding.UTF8.GetBytes("Flow Rate: 12.5 mL/min"), "12.5", TimeSpan.Zero, LogLevel.Information, "DEV1")))
            {
                IsBackground = true
            };
            bg.Start();
            bg.Join();
            vm.ClearTelemetry();
            StaTestHelper.DrainDispatcher(dispatcher);

            vm.TelemetryItems.ShouldBeEmpty();
        });
    }

    [Theory]
    [InlineData("CRITICAL", 1, "ALM_TEMP")]
    [InlineData("WARNING", 1, "ALM_FLOW")]
    [InlineData("DEV1", 1, "ALM_TEMP")]
    [InlineData("", 2, null)]
    public void AlarmList_FilterTextFiltersView_AndClearRemovesItems(string filterText, int expectedCount, string? expectedFirstCode)
    {
        var clock = TestClock.Create();
        StaTestHelper.Run(dispatcher =>
        {
            var vm = new AlarmListViewModel(dispatcher);
            vm.OnPacketTrace(new PacketTraceRecord(
                clock.GetUtcNow().UtcDateTime, PacketDirection.Rx, TrafficKind.SpontaneousAlarm,
                "ALM_TEMP", Encoding.UTF8.GetBytes("High temp"), "High temp", TimeSpan.Zero, LogLevel.Critical, "DEV1"));
            vm.OnPacketTrace(new PacketTraceRecord(
                clock.AdvanceAndGetUtcNow(TimeSpan.FromMilliseconds(10)).UtcDateTime, PacketDirection.Rx, TrafficKind.SpontaneousAlarm,
                "ALM_FLOW", Encoding.UTF8.GetBytes("Low flow"), "Low flow", TimeSpan.Zero, LogLevel.Warning, "DEV2"));

            vm.FilterText = filterText;
            var filtered = vm.AlarmsView.Cast<AlarmDisplayModel>().ToList();
            filtered.Count.ShouldBe(expectedCount);
            if (expectedFirstCode is not null)
            {
                filtered[0].AlarmCode.ShouldBe(expectedFirstCode);
            }

            vm.ClearAlarms();
            vm.Alarms.ShouldBeEmpty();
        });
    }

    [Fact]
    public void RawPacketLogStream_BatchesFlush_CapsAtMax_AndRespectsFilterSnapshot()
    {
        var clock = TestClock.Create();
        StaTestHelper.Run(dispatcher =>
        {
            using var vm = new RawPacketLogStreamViewModel(dispatcher, maxLogCount: 5);
            vm.FilterText = "MATCH";

            for (int i = 0; i < 10; i++)
            {
                string payload = i % 2 == 0 ? $"MATCH_{i}" : $"SKIP_{i}";
                vm.OnPacketTrace(new PacketTraceRecord(
                    clock.AdvanceAndGetUtcNow(TimeSpan.FromMilliseconds(1)).UtcDateTime, PacketDirection.Rx, TrafficKind.PeriodicTelemetry,
                    "TAG", Encoding.UTF8.GetBytes(payload), payload, TimeSpan.FromMilliseconds(1), LogLevel.Information, "DEV1"));
            }

            // Before FlushPending, UI collection is not flooded synchronously.
            vm.Packets.ShouldBeEmpty();

            vm.FlushPending();
            vm.Packets.Count.ShouldBe(5);
            vm.Packets.ShouldAllBe(p => p.AsciiPreview.Contains("MATCH_", StringComparison.Ordinal));
            vm.Packets[0].AsciiPreview.ShouldBe("MATCH_8");

            vm.ClearLogs();
            vm.Packets.ShouldBeEmpty();
        });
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
    public void LocKeyConverter_ResolvesKnownResxKeysAndFallsBackOnUnknown(string key, bool expectFallback)
    {
        var previous = KableLocalizer.Instance.CurrentCulture;
        try
        {
            KableLocalizer.Instance.SetCulture(CultureInfo.GetCultureInfo("en-US"));
            var converter = new LocKeyConverter(key);
            string text = converter.Convert(null, typeof(string), null, CultureInfo.InvariantCulture).ShouldBeOfType<string>();
            if (expectFallback)
            {
                text.ShouldBe(key);
            }
            else
            {
                text.ShouldNotBe(key);
            }
        }
        finally
        {
            KableLocalizer.Instance.SetCulture(previous);
        }
    }

    [Fact]
    public void ConfigStudio_MainViewModel_SanitizesStructName_DefaultsOpcUaSecure_AndDisposesCleanly()
    {
        StaTestHelper.Run(_ =>
        {
            using var vm = new MainViewModel();
            vm.Profile.DeviceName = "123 Pump-Main (A)";
            vm.SelectTransport(TransportType.OpcUa);

            vm.GeneratedCSharpPreview.ShouldContain("public readonly struct _123PumpMainATelemetryPacket");
            vm.GeneratedTomlPreview.ShouldContain("auto_accept_certificates = false");
            vm.GeneratedTomlPreview.ShouldNotContain("auto_accept_certificates = true");

            vm.ToggleSimulation();
            vm.IsSimulatorRunning.ShouldBeTrue();
            vm.Dispose();
            vm.IsSimulatorRunning.ShouldBeFalse();
        });
    }

    [Fact]
    public void IosTheme_LoadsCleanly_AndAllBrushesAreFrozen()
    {
        StaTestHelper.Run(_ =>
        {
            var dict = new System.Windows.ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/Kable.UI.Wpf;component/Themes/IosTheme.xaml", UriKind.Absolute)
            };

            (dict.Contains("IosDataGridStyle") || dict.MergedDictionaries.Any(m => m.Contains("IosDataGridStyle"))).ShouldBeTrue();
            var colors = dict.MergedDictionaries.First(m => m.Source?.OriginalString.EndsWith("IosTheme.Colors.xaml", StringComparison.OrdinalIgnoreCase) == true);
            var brushes = colors.Values.OfType<System.Windows.Media.SolidColorBrush>().ToList();
            brushes.ShouldNotBeEmpty();
            brushes.ShouldAllBe(b => b.IsFrozen);
        });
    }
}
