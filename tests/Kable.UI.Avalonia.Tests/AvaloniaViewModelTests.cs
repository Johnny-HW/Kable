using System;
using System.Linq;
using System.Text;
using Common.Testing.Time;
using Common.Testing.Traits;
using Kable.Core;
using Kable.Observability;
using Kable.UI.Avalonia.ViewModels;
using Shouldly;
using Xunit;

namespace Kable.UI.Avalonia.Tests;

[Trait(TestCategories.Category, TestCategories.UI)]
public sealed class AvaloniaViewModelTests
{
    [Fact]
    public void CommTerminal_RoutesAllTrafficKinds_AndLogsRawOnce()
    {
        var clock = TestClock.Create();
        using var terminal = new CommTerminalViewModel();
        string? capturedTag = null;
        string? capturedVal = null;
        string? capturedUnit = null;
        terminal.TelemetryUpdated += (tag, val, unit) =>
        {
            capturedTag = tag;
            capturedVal = val;
            capturedUnit = unit;
        };

        terminal.OnPacketTrace(new PacketTraceRecord(
            clock.GetUtcNow().UtcDateTime, PacketDirection.Rx, TrafficKind.PeriodicTelemetry,
            "Chamber Temperature", Encoding.UTF8.GetBytes("Chamber Temperature: 24.8 °C"),
            "24.8", TimeSpan.FromMilliseconds(2), LogLevel.Information, "DEV1"));

        terminal.OnPacketTrace(new PacketTraceRecord(
            clock.AdvanceAndGetUtcNow(TimeSpan.FromMilliseconds(10)).UtcDateTime, PacketDirection.Tx, TrafficKind.AperiodicCommand,
            "SET_TEMP", Encoding.UTF8.GetBytes("TEMP=25.0"),
            "TEMP=25.0", TimeSpan.FromMilliseconds(1), LogLevel.Information, "DEV1"));

        terminal.OnPacketTrace(new PacketTraceRecord(
            clock.AdvanceAndGetUtcNow(TimeSpan.FromMilliseconds(10)).UtcDateTime, PacketDirection.Rx, TrafficKind.SpontaneousAlarm,
            "ALM_OVERTEMP", Encoding.UTF8.GetBytes("Overtemp"),
            "Overtemp", TimeSpan.Zero, LogLevel.Critical, "DEV1"));

        terminal.TelemetryStream.RawLogStream.FlushPending();

        terminal.TelemetryStream.RawLogStream.Packets.Count.ShouldBe(3);
        terminal.TelemetryStream.TelemetryItems.ShouldHaveSingleItem();
        terminal.CommandConsole.Packets.ShouldHaveSingleItem();
        terminal.AlarmList.Alarms.ShouldHaveSingleItem();
        terminal.TelemetryStream.TelemetryItems[0].Unit.ShouldBe("°C");
        capturedTag.ShouldBe("Chamber Temperature");
        capturedVal.ShouldBe("24.8");
        capturedUnit.ShouldBe("°C");
    }

    [Theory]
    [InlineData("Pressure", 1, "Line Pressure")]
    [InlineData("kPa", 1, "Line Pressure")]
    [InlineData("", 2, null)]
    [InlineData("NONEXISTENT", 0, null)]
    public void TelemetryStream_FilterTextFiltersItems_AndClearResets(string filterText, int expectedCount, string? expectedFirstParam)
    {
        var clock = TestClock.Create();
        using var vm = new TelemetryStreamViewModel();
        vm.RegisterUnit("Line Pressure", "kPa");

        vm.OnPacketTrace(new PacketTraceRecord(
            clock.GetUtcNow().UtcDateTime, PacketDirection.Rx, TrafficKind.PeriodicTelemetry,
            "Chamber Temperature", Encoding.UTF8.GetBytes("Chamber Temperature: 24.8 °C"), "24.8", TimeSpan.Zero, LogLevel.Information, "DEV1"));
        vm.OnPacketTrace(new PacketTraceRecord(
            clock.AdvanceAndGetUtcNow(TimeSpan.FromMilliseconds(10)).UtcDateTime, PacketDirection.Rx, TrafficKind.PeriodicTelemetry,
            "Line Pressure", Encoding.UTF8.GetBytes("Line Pressure: 101.3"), "101.3", TimeSpan.Zero, LogLevel.Information, "DEV1"));

        vm.FilterText = filterText;
        vm.FilteredTelemetryItems.Count.ShouldBe(expectedCount);
        if (expectedFirstParam is not null)
        {
            vm.FilteredTelemetryItems[0].ParameterName.ShouldBe(expectedFirstParam);
        }

        vm.TogglePause();
        vm.IsPaused.ShouldBeTrue();
        vm.OnPacketTrace(new PacketTraceRecord(
            clock.AdvanceAndGetUtcNow(TimeSpan.FromMilliseconds(10)).UtcDateTime, PacketDirection.Rx, TrafficKind.PeriodicTelemetry,
            "Flow", Encoding.UTF8.GetBytes("10.0"), "10.0", TimeSpan.Zero, LogLevel.Information, "DEV1"));
        vm.TelemetryItems.Count.ShouldBe(2);

        vm.ClearTelemetry();
        vm.TelemetryItems.ShouldBeEmpty();
        vm.FilteredTelemetryItems.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("CRITICAL", 1, "ALM_TEMP")]
    [InlineData("WARNING", 1, "ALM_FLOW")]
    [InlineData("DEV1", 1, "ALM_TEMP")]
    [InlineData("", 2, null)]
    public void AlarmList_FilterTextFiltersAlarms_AndClearRemovesItems(string filterText, int expectedCount, string? expectedFirstCode)
    {
        var clock = TestClock.Create();
        var vm = new AlarmListViewModel();
        vm.OnPacketTrace(new PacketTraceRecord(
            clock.GetUtcNow().UtcDateTime, PacketDirection.Rx, TrafficKind.SpontaneousAlarm,
            "ALM_TEMP", Encoding.UTF8.GetBytes("High temp"), "High temp", TimeSpan.Zero, LogLevel.Critical, "DEV1"));
        vm.OnPacketTrace(new PacketTraceRecord(
            clock.AdvanceAndGetUtcNow(TimeSpan.FromMilliseconds(10)).UtcDateTime, PacketDirection.Rx, TrafficKind.SpontaneousAlarm,
            "ALM_FLOW", Encoding.UTF8.GetBytes("Low flow"), "Low flow", TimeSpan.Zero, LogLevel.Warning, "DEV2"));

        vm.FilterText = filterText;
        vm.FilteredAlarms.Count.ShouldBe(expectedCount);
        if (expectedFirstCode is not null)
        {
            vm.FilteredAlarms[0].AlarmCode.ShouldBe(expectedFirstCode);
        }

        vm.ClearAlarms();
        vm.Alarms.ShouldBeEmpty();
        vm.FilteredAlarms.ShouldBeEmpty();
    }

    [Fact]
    public void RawPacketLogStream_BatchesFlush_CapsAtMax_AndUpdatesHealthMetrics()
    {
        var clock = TestClock.Create();
        using var vm = new RawPacketLogStreamViewModel(maxLogCount: 5);
        vm.FilterText = "MATCH";

        for (int i = 0; i < 10; i++)
        {
            string payload = i % 2 == 0 ? $"MATCH_{i}" : $"SKIP_{i}";
            vm.OnPacketTrace(new PacketTraceRecord(
                clock.AdvanceAndGetUtcNow(TimeSpan.FromMilliseconds(1)).UtcDateTime, PacketDirection.Rx, TrafficKind.PeriodicTelemetry,
                "TAG", Encoding.UTF8.GetBytes(payload), payload, TimeSpan.FromMilliseconds(1), LogLevel.Information, "DEV1"));
        }

        vm.Packets.ShouldBeEmpty();

        vm.FlushPending();
        vm.Packets.Count.ShouldBe(5);
        vm.Packets.ShouldAllBe(p => p.AsciiPreview.Contains("MATCH_", StringComparison.Ordinal));
        vm.Packets[0].AsciiPreview.ShouldBe("MATCH_8");

        vm.UpdateHealthMetrics(new CommHealthMetrics(
            DeviceConnectionState.Connected,
            1.5,
            2.2,
            3.0,
            100,
            98,
            2,
            clock.GetUtcNow().UtcDateTime));
        vm.ConnectionState.ShouldBe(DeviceConnectionState.Connected);
        vm.StateBadgeColor.ShouldBe("#34C759");
        vm.RttText.ShouldContain("1.5 ms");

        vm.ClearLogs();
        vm.Packets.ShouldBeEmpty();
    }
}
