using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kable.Core;
using Kable.Observability;
using Kable.Protocol;
using Kable.UI.Avalonia.Models;
using Kable.UI.Avalonia.Services;

namespace Kable.UI.Avalonia.ViewModels;

public partial class CommandConsoleViewModel : ObservableObject, ICommObserver, IPacketLogViewModel
{
    private readonly Dispatcher? _dispatcher;
    private readonly int _maxLogCount;
    private readonly IPacketLogExportService _logExportService;

    [ObservableProperty]
    private bool _isPaused;

    [ObservableProperty]
    private string _filterText = string.Empty;

    [ObservableProperty]
    private PacketDisplayModel? _selectedPacket;

    [ObservableProperty]
    private string _manualCommandText = string.Empty;

    [ObservableProperty]
    private string _commandSearchText = string.Empty;

    [ObservableProperty]
    private SettingParameterModel? _selectedSetting;

    public ObservableCollection<PacketDisplayModel> Packets { get; } = new();

    public ObservableCollection<PacketDisplayModel> FilteredPackets { get; } = new();

    public ObservableCollection<SettingParameterModel> AllSettingParameters { get; } = new();

    public ObservableCollection<SettingParameterModel> FilteredSettingParameters { get; } = new();

    ObservableCollection<PacketDisplayModel> IPacketLogViewModel.Packets => FilteredPackets;

    public ChannelReader<PacketTraceRecord> CommandStream => throw new NotSupportedException();
    public ChannelReader<PacketTraceRecord> PeriodicStream => throw new NotSupportedException();
    public ChannelReader<PacketTraceRecord> AlarmStream => throw new NotSupportedException();

    public event Func<string, Task>? ManualSendRequested;

    public CommandConsoleViewModel(Dispatcher? dispatcher = null, int maxLogCount = 1000)
        : this(dispatcher, maxLogCount, AvaloniaPacketLogExportService.Instance)
    {
    }

    public CommandConsoleViewModel(Dispatcher? dispatcher, int maxLogCount, IPacketLogExportService? logExportService)
    {
        _dispatcher = dispatcher;
        _maxLogCount = Math.Max(1, maxLogCount);
        _logExportService = logExportService ?? AvaloniaPacketLogExportService.Instance;
        RefreshFilteredCommands();
        _selectedSetting = FilteredSettingParameters.Count > 0 ? FilteredSettingParameters[0] : null;
    }

    public void LoadCommands(IEnumerable<CommandDefinition>? commandDefs)
    {
        AllSettingParameters.Clear();
        if (commandDefs is not null)
        {
            foreach (var def in commandDefs)
            {
                AllSettingParameters.Add(SettingParameterModel.FromDefinition(def));
            }
        }

        RefreshFilteredCommands();
        SelectedSetting = FilteredSettingParameters.Count > 0 ? FilteredSettingParameters[0] : null;
    }

    public void LoadScheduledCommands(IEnumerable<ScheduledCommandItem>? scheduledItems)
    {
        AllSettingParameters.Clear();
        if (scheduledItems is not null)
        {
            foreach (var item in scheduledItems)
            {
                if (item.IsEnabled && item.Mode == CommandExecutionMode.Aperiodic)
                {
                    AllSettingParameters.Add(SettingParameterModel.FromDefinition(item.Definition));
                }
            }
        }

        RefreshFilteredCommands();
        SelectedSetting = FilteredSettingParameters.Count > 0 ? FilteredSettingParameters[0] : null;
    }

    partial void OnCommandSearchTextChanged(string value)
    {
        RefreshFilteredCommands();
    }

    partial void OnFilterTextChanged(string value)
    {
        AvaloniaDispatcherHelper.DispatchOrRun(_dispatcher, RefreshFilteredPackets);
    }

    public void RefreshFilteredCommands()
    {
        FilteredSettingParameters.Clear();
        string query = CommandSearchText?.Trim() ?? string.Empty;

        foreach (var p in AllSettingParameters)
        {
            if (string.IsNullOrWhiteSpace(query) ||
                p.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                p.Id.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                p.CommandPrefix.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                FilteredSettingParameters.Add(p);
            }
        }
    }

    public void OnPacketTrace(in PacketTraceRecord trace)
    {
        if (trace.Kind != TrafficKind.AperiodicCommand || IsPaused)
        {
            return;
        }

        var raw = trace.RawBytes.ToArray();
        string ascii = PacketDisplayFactory.FormatAsciiPreview(in trace, raw);
        var model = PacketDisplayFactory.Create(in trace, raw, ascii);

        AvaloniaDispatcherHelper.DispatchAsync(_dispatcher, () =>
        {
            if (Packets.Count >= _maxLogCount)
            {
                Packets.RemoveAt(Packets.Count - 1);
            }

            Packets.Insert(0, model);
            if (MatchesPacketFilter(model))
            {
                if (FilteredPackets.Count >= _maxLogCount)
                {
                    FilteredPackets.RemoveAt(FilteredPackets.Count - 1);
                }

                FilteredPackets.Insert(0, model);
            }
        });
    }

    private void RefreshFilteredPackets()
    {
        FilteredPackets.Clear();
        foreach (var pkt in Packets)
        {
            if (MatchesPacketFilter(pkt))
            {
                FilteredPackets.Add(pkt);
            }
        }
    }

    private bool MatchesPacketFilter(PacketDisplayModel pkt)
    {
        string query = FilterText?.Trim() ?? string.Empty;
        if (query.Length == 0)
        {
            return true;
        }

        return pkt.AsciiPreview.Contains(query, StringComparison.OrdinalIgnoreCase)
            || pkt.DeviceId.Contains(query, StringComparison.OrdinalIgnoreCase)
            || pkt.Kind.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    [RelayCommand]
    public void ClearLogs()
    {
        Packets.Clear();
        FilteredPackets.Clear();
        SelectedPacket = null;
    }

    [RelayCommand]
    public void TogglePause()
    {
        IsPaused = !IsPaused;
    }

    [RelayCommand]
    public async Task ExportToFileAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            _ = await _logExportService.ExportPacketsWithDialogAsync(
                Packets,
                "Export Aperiodic Command Logs",
                "Kable_CommandLogs",
                "Kable Aperiodic Command & Setting Trace Log",
                cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException)
        {
            Debug.WriteLine($"[CommandConsoleViewModel] ExportToFileAsync failed: {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task SendManualCommandAsync()
    {
        if (string.IsNullOrWhiteSpace(ManualCommandText))
        {
            return;
        }

        _ = await InvokeManualSendRequestedAsync(ManualCommandText);
    }

    [RelayCommand]
    public async Task ApplySettingAsync(SettingParameterModel? setting)
    {
        var target = setting ?? SelectedSetting;
        if (target is null)
        {
            return;
        }

        string payload = target.BuildPayload();
        target.LastAckMessage = $"Sending: {payload}";

        if (await InvokeManualSendRequestedAsync(payload))
        {
            target.LastAckMessage = string.Create(CultureInfo.InvariantCulture, $"Applied ({DateTime.Now:HH:mm:ss})");
        }
    }

    private async Task<bool> InvokeManualSendRequestedAsync(string payload)
    {
        var handlers = ManualSendRequested;
        if (handlers is null)
        {
            return false;
        }

        var tasks = handlers.GetInvocationList()
            .Cast<Func<string, Task>>()
            .Select(handler => handler(payload));
        await Task.WhenAll(tasks);
        return true;
    }
}
