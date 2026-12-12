using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Threading;
using System.Threading.Channels;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kable.Core;
using Kable.Observability;
using Kable.UI.Avalonia.Services;

namespace Kable.UI.Avalonia.ViewModels;

public partial class AlarmListViewModel : ObservableObject, ICommObserver
{
    private readonly Dispatcher? _dispatcher;
    private long _clearGeneration;

    [ObservableProperty]
    private string _filterText = string.Empty;

    public ObservableCollection<AlarmDisplayModel> Alarms { get; } = new();

    public ObservableCollection<AlarmDisplayModel> FilteredAlarms { get; } = new();

    public ChannelReader<PacketTraceRecord> CommandStream => throw new NotSupportedException();
    public ChannelReader<PacketTraceRecord> PeriodicStream => throw new NotSupportedException();
    public ChannelReader<PacketTraceRecord> AlarmStream => throw new NotSupportedException();

    public AlarmListViewModel(Dispatcher? dispatcher = null)
    {
        _dispatcher = dispatcher;
    }

    public void OnPacketTrace(in PacketTraceRecord trace)
    {
        if (trace.Kind != TrafficKind.SpontaneousAlarm)
        {
            return;
        }

        string alarmCode = !string.IsNullOrEmpty(trace.Tag) ? trace.Tag : "ALM_COMM_EVT";
        string severity = trace.Level >= LogLevel.Critical ? "CRITICAL" :
                          trace.Level >= LogLevel.Error ? "ERROR" : "WARNING";
        string color = string.Equals(severity, "CRITICAL", StringComparison.Ordinal) ? "#F38BA8" :
                       string.Equals(severity, "ERROR", StringComparison.Ordinal) ? "#FAB387" : "#F9E2AF";

        var model = new AlarmDisplayModel
        {
            AlarmCode = alarmCode,
            Severity = severity,
            SeverityColor = color,
            Message = trace.ParsedText ?? $"Alarm event triggered on {trace.DeviceId}",
            Timestamp = trace.TimestampUtc.ToLocalTime().ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture),
            DeviceId = trace.DeviceId,
            State = "ACTIVE"
        };

        long generation = Volatile.Read(ref _clearGeneration);
        DispatchToUi(() =>
        {
            if (Volatile.Read(ref _clearGeneration) != generation)
            {
                return;
            }

            if (Alarms.Count >= 500)
            {
                Alarms.RemoveAt(Alarms.Count - 1);
            }

            Alarms.Insert(0, model);
            if (MatchesFilter(model))
            {
                if (FilteredAlarms.Count >= 500)
                {
                    FilteredAlarms.RemoveAt(FilteredAlarms.Count - 1);
                }

                FilteredAlarms.Insert(0, model);
            }
        });
    }

    partial void OnFilterTextChanged(string value)
    {
        DispatchToUi(RefreshFilteredAlarms);
    }

    private void RefreshFilteredAlarms()
    {
        FilteredAlarms.Clear();
        foreach (var alarm in Alarms)
        {
            if (MatchesFilter(alarm))
            {
                FilteredAlarms.Add(alarm);
            }
        }
    }

    private bool MatchesFilter(AlarmDisplayModel alarm)
    {
        string query = FilterText?.Trim() ?? string.Empty;
        if (query.Length == 0)
        {
            return true;
        }

        return alarm.AlarmCode.Contains(query, StringComparison.OrdinalIgnoreCase)
            || alarm.Severity.Contains(query, StringComparison.OrdinalIgnoreCase)
            || alarm.Message.Contains(query, StringComparison.OrdinalIgnoreCase)
            || alarm.DeviceId.Contains(query, StringComparison.OrdinalIgnoreCase)
            || alarm.State.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private void DispatchToUi(Action action) => AvaloniaDispatcherHelper.DispatchOrRun(_dispatcher, action);

    [RelayCommand]
    public void ClearAlarms()
    {
        Interlocked.Increment(ref _clearGeneration);
        DispatchToUi(() =>
        {
            Alarms.Clear();
            FilteredAlarms.Clear();
        });
    }
}
