using System;
using System.Linq;
using System.Text;
using Kable.Core;
using Kable.Observability;
using Kable.UI.Avalonia.ViewModels;
using Xunit;

namespace Kable.UI.Avalonia.Tests;

public sealed class AvaloniaViewModelTests
{
    [Fact]
    public void CommTerminal_RoutesAllTrafficKinds_AndLogsRawOnce()
    {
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
            DateTime.UtcNow, PacketDirection.Rx, TrafficKind.PeriodicTelemetry,
            "Chamber Temperature", Encoding.UTF8.GetBytes("Chamber Temperature: 24.8 °C"),
            "24.8", TimeSpan.FromMilliseconds(2), LogLevel.Information, "DEV1"));

        terminal.OnPacketTrace(new PacketTraceRecord(
            DateTime.UtcNow, PacketDirection.Tx, TrafficKind.AperiodicCommand,
            "SET_TEMP", Encoding.UTF8.GetBytes("TEMP=25.0"),
            "TEMP=25.0", TimeSpan.FromMilliseconds(1), LogLevel.Information, "DEV1"));

        terminal.OnPacketTrace(new PacketTraceRecord(
            DateTime.UtcNow, PacketDirection.Rx, TrafficKind.SpontaneousAlarm,
            "ALM_OVERTEMP", Encoding.UTF8.GetBytes("Overtemp"),
            "Overtemp", TimeSpan.Zero, LogLevel.Critical, "DEV1"));

        terminal.TelemetryStream.RawLogStream.FlushPending();

        Assert.Equal(3, terminal.TelemetryStream.RawLogStream.Packets.Count);
        Assert.Single(terminal.TelemetryStream.TelemetryItems);
        Assert.Single(terminal.CommandConsole.Packets);
        Assert.Single(terminal.AlarmList.Alarms);
        Assert.Equal("°C", terminal.TelemetryStream.TelemetryItems[0].Unit);
        Assert.Equal("Chamber Temperature", capturedTag);
        Assert.Equal("24.8", capturedVal);
        Assert.Equal("°C", capturedUnit);
    }

    [Theory]
    [InlineData("Pressure", 1, "Line Pressure")]
    [InlineData("kPa", 1, "Line Pressure")]
    [InlineData("", 2, null)]
    [InlineData("NONEXISTENT", 0, null)]
    public void TelemetryStream_FilterTextFiltersItems_AndClearResets(string filterText, int expectedCount, string? expectedFirstParam)
    {
        using var vm = new TelemetryStreamViewModel();
        vm.RegisterUnit("Line Pressure", "kPa");

        vm.OnPacketTrace(new PacketTraceRecord(
            DateTime.UtcNow, PacketDirection.Rx, TrafficKind.PeriodicTelemetry,
            "Chamber Temperature", Encoding.UTF8.GetBytes("Chamber Temperature: 24.8 °C"), "24.8", TimeSpan.Zero, LogLevel.Information, "DEV1"));
        vm.OnPacketTrace(new PacketTraceRecord(
            DateTime.UtcNow, PacketDirection.Rx, TrafficKind.PeriodicTelemetry,
            "Line Pressure", Encoding.UTF8.GetBytes("Line Pressure: 101.3"), "101.3", TimeSpan.Zero, LogLevel.Information, "DEV1"));

        vm.FilterText = filterText;
        Assert.Equal(expectedCount, vm.FilteredTelemetryItems.Count);
        if (expectedFirstParam is not null)
        {
            Assert.Equal(expectedFirstParam, vm.FilteredTelemetryItems[0].ParameterName);
        }

        vm.TogglePause();
        Assert.True(vm.IsPaused);
        vm.OnPacketTrace(new PacketTraceRecord(
            DateTime.UtcNow, PacketDirection.Rx, TrafficKind.PeriodicTelemetry,
            "Flow", Encoding.UTF8.GetBytes("10.0"), "10.0", TimeSpan.Zero, LogLevel.Information, "DEV1"));
        Assert.Equal(2, vm.TelemetryItems.Count);

        vm.ClearTelemetry();
        Assert.Empty(vm.TelemetryItems);
        Assert.Empty(vm.FilteredTelemetryItems);
    }

    [Theory]
    [InlineData("CRITICAL", 1, "ALM_TEMP")]
    [InlineData("WARNING", 1, "ALM_FLOW")]
    [InlineData("DEV1", 1, "ALM_TEMP")]
    [InlineData("", 2, null)]
    public void AlarmList_FilterTextFiltersAlarms_AndClearRemovesItems(string filterText, int expectedCount, string? expectedFirstCode)
    {
        var vm = new AlarmListViewModel();
        vm.OnPacketTrace(new PacketTraceRecord(
            DateTime.UtcNow, PacketDirection.Rx, TrafficKind.SpontaneousAlarm,
            "ALM_TEMP", Encoding.UTF8.GetBytes("High temp"), "High temp", TimeSpan.Zero, LogLevel.Critical, "DEV1"));
        vm.OnPacketTrace(new PacketTraceRecord(
            DateTime.UtcNow, PacketDirection.Rx, TrafficKind.SpontaneousAlarm,
            "ALM_FLOW", Encoding.UTF8.GetBytes("Low flow"), "Low flow", TimeSpan.Zero, LogLevel.Warning, "DEV2"));

        vm.FilterText = filterText;
        Assert.Equal(expectedCount, vm.FilteredAlarms.Count);
        if (expectedFirstCode is not null)
        {
            Assert.Equal(expectedFirstCode, vm.FilteredAlarms[0].AlarmCode);
        }

        vm.ClearAlarms();
        Assert.Empty(vm.Alarms);
        Assert.Empty(vm.FilteredAlarms);
    }

    [Fact]
    public void RawPacketLogStream_BatchesFlush_CapsAtMax_AndUpdatesHealthMetrics()
    {
        using var vm = new RawPacketLogStreamViewModel(maxLogCount: 5);
        vm.FilterText = "MATCH";

        for (int i = 0; i < 10; i++)
        {
            string payload = i % 2 == 0 ? $"MATCH_{i}" : $"SKIP_{i}";
            vm.OnPacketTrace(new PacketTraceRecord(
                DateTime.UtcNow, PacketDirection.Rx, TrafficKind.PeriodicTelemetry,
                "TAG", Encoding.UTF8.GetBytes(payload), payload, TimeSpan.FromMilliseconds(1), LogLevel.Information, "DEV1"));
        }

        Assert.Empty(vm.Packets);

        vm.FlushPending();
        Assert.Equal(5, vm.Packets.Count);
        Assert.All(vm.Packets, p => Assert.Contains("MATCH_", p.AsciiPreview, StringComparison.Ordinal));
        Assert.Equal("MATCH_8", vm.Packets[0].AsciiPreview);

        vm.UpdateHealthMetrics(new CommHealthMetrics(
            DeviceConnectionState.Connected,
            1.5,
            2.2,
            3.0,
            100,
            98,
            2,
            DateTime.UtcNow));
        Assert.Equal(DeviceConnectionState.Connected, vm.ConnectionState);
        Assert.Equal("#34C759", vm.StateBadgeColor);
        Assert.Contains("1.5 ms", vm.RttText, StringComparison.Ordinal);

        vm.ClearLogs();
        Assert.Empty(vm.Packets);
    }
}
