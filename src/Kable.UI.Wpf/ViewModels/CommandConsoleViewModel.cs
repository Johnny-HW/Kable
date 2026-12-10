namespace Kable.UI.Wpf.ViewModels;

using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Channels;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kable.Core;
using Kable.Observability;
using Kable.UI.Wpf.Models;
using Kable.UI.Wpf.Services;

public partial class CommandConsoleViewModel : ObservableObject, ICommObserver
{
    private readonly Dispatcher _dispatcher;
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

    public ObservableCollection<SettingParameterModel> AllSettingParameters { get; } = new();

    public ObservableCollection<SettingParameterModel> FilteredSettingParameters { get; } = new();

    public ChannelReader<PacketTraceRecord> CommandStream => throw new NotSupportedException();
    public ChannelReader<PacketTraceRecord> PeriodicStream => throw new NotSupportedException();
    public ChannelReader<PacketTraceRecord> AlarmStream => throw new NotSupportedException();

    public event Func<string, Task>? ManualSendRequested;

    public CommandConsoleViewModel(Dispatcher? dispatcher = null, int maxLogCount = 1000)
        : this(dispatcher, maxLogCount, WpfPacketLogExportService.Instance)
    {
    }

    public CommandConsoleViewModel(Dispatcher? dispatcher, int maxLogCount, IPacketLogExportService? logExportService)
    {
        _dispatcher = dispatcher ?? (Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher);
        _maxLogCount = maxLogCount;
        _logExportService = logExportService ?? WpfPacketLogExportService.Instance;
        RefreshFilteredCommands();
        _selectedSetting = FilteredSettingParameters.Count > 0 ? FilteredSettingParameters[0] : null;
    }

    /// <summary>
    /// 외부에서 순수 명령어 정의 구조체(CommandDefinition) 목록을 주입하여 수시 명령 콘솔 파라미터 셋을 동적 구성
    /// </summary>
    public void LoadCommands(IEnumerable<Kable.Protocol.CommandDefinition> commandDefs)
    {
        AllSettingParameters.Clear();
        if (commandDefs != null)
        {
            foreach (var def in commandDefs)
            {
                AllSettingParameters.Add(SettingParameterModel.FromDefinition(def));
            }
        }
        RefreshFilteredCommands();
        SelectedSetting = FilteredSettingParameters.Count > 0 ? FilteredSettingParameters[0] : null;
    }

    /// <summary>
    /// 외부에서 상시/수시 스케줄링 목록(ScheduledCommandItem)을 주입받아 수시(Aperiodic) 모드인 항목만 자동으로 필터링하여 구성
    /// </summary>
    public void LoadScheduledCommands(IEnumerable<Kable.Protocol.ScheduledCommandItem> scheduledItems)
    {
        AllSettingParameters.Clear();
        if (scheduledItems != null)
        {
            foreach (var item in scheduledItems)
            {
                if (item.IsEnabled && item.Mode == Kable.Protocol.CommandExecutionMode.Aperiodic)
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
        // 수시 통신 (명령/응답)만 필터링 - 상시(Periodic) 및 알람(Alarm)은 제외
        if (trace.Kind != TrafficKind.AperiodicCommand) return;
        if (IsPaused) return;

        var raw = trace.RawBytes.ToArray();
        var model = new PacketDisplayModel
        {
            SequenceNo = trace.SequenceNo,
            Timestamp = trace.TimestampUtc.ToLocalTime().ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture),
            Direction = trace.Direction == PacketDirection.Tx ? "TX ➡" : "RX ⬅",
            DeviceId = trace.DeviceId,
            Kind = trace.Tag.Length > 0 ? trace.Tag : trace.Kind.ToString(),
            Length = raw.Length,
            AsciiPreview = trace.ParsedText ?? Encoding.ASCII.GetString(raw).Replace("\r", "\\r", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal),
            HexDump = HexDumpFormatter.Format(raw),
            LatencyMs = trace.Latency > TimeSpan.Zero ? string.Create(CultureInfo.InvariantCulture, $"{trace.Latency.TotalMilliseconds:F1} ms") : "-"
        };

        _dispatcher.DispatchAsync(() =>
        {
            if (Packets.Count >= _maxLogCount)
            {
                Packets.RemoveAt(Packets.Count - 1);
            }
            Packets.Insert(0, model);
        });
    }

    [RelayCommand]
    public void ClearLogs()
    {
        Packets.Clear();
        SelectedPacket = null;
    }

    [RelayCommand]
    public void TogglePause()
    {
        IsPaused = !IsPaused;
    }

    [RelayCommand]
    public void ExportToFile()
    {
        try
        {
            _logExportService.ExportPacketsWithDialog(
                Packets,
                "Export Aperiodic Command Logs",
                "Kable_CommandLogs",
                "Kable Aperiodic Command & Setting Trace Log");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException)
        {
            Debug.WriteLine($"[CommandConsoleViewModel] ExportToFile failed: {ex.Message}");
        }
    }

    [RelayCommand]
    public async Task SendManualCommandAsync()
    {
        if (string.IsNullOrWhiteSpace(ManualCommandText)) return;

        await InvokeManualSendRequestedAsync(ManualCommandText);
    }

    [RelayCommand]
    public async Task ApplySettingAsync(SettingParameterModel? setting)
    {
        var target = setting ?? SelectedSetting;
        if (target == null) return;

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
        if (handlers == null)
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
