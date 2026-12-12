using System;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kable.Core;
using Kable.Observability;
using Kable.UI.Avalonia.Services;

namespace Kable.UI.Avalonia.ViewModels;

public sealed partial class TelemetryStreamViewModel : ObservableObject, ICommObserver, IDisposable
{
    private readonly Dispatcher? _dispatcher;
    private readonly ConcurrentDictionary<string, TelemetryItemModel> _itemsMap = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> _knownUnits = new(StringComparer.OrdinalIgnoreCase);
    private long _clearGeneration;

    [ObservableProperty]
    private bool _isPaused;

    [ObservableProperty]
    private string _filterText = string.Empty;

    public ObservableCollection<TelemetryItemModel> TelemetryItems { get; } = new();

    public ObservableCollection<TelemetryItemModel> FilteredTelemetryItems { get; } = new();

    public RawPacketLogStreamViewModel RawLogStream { get; }

    public ChannelReader<PacketTraceRecord> CommandStream => throw new NotSupportedException();
    public ChannelReader<PacketTraceRecord> PeriodicStream => throw new NotSupportedException();
    public ChannelReader<PacketTraceRecord> AlarmStream => throw new NotSupportedException();

    public TelemetryStreamViewModel(Dispatcher? dispatcher = null, int maxLogCount = 1000)
    {
        _dispatcher = dispatcher;
        RawLogStream = new RawPacketLogStreamViewModel(dispatcher, maxLogCount);
    }

    public void RegisterUnit(string parameterName, string unit)
    {
        if (!string.IsNullOrWhiteSpace(parameterName) && !string.IsNullOrWhiteSpace(unit))
        {
            _knownUnits[parameterName.Trim()] = unit.Trim();
        }
    }

    public void OnPacketTrace(in PacketTraceRecord trace)
    {
        _ = OnPacketTraceCore(in trace, forwardToRawLog: true);
    }

    internal string OnPacketTraceCore(in PacketTraceRecord trace, bool forwardToRawLog)
    {
        if (trace.Kind != TrafficKind.PeriodicTelemetry || IsPaused)
        {
            return string.Empty;
        }

        if (forwardToRawLog)
        {
            RawLogStream.OnPacketTrace(in trace);
        }

        string paramName = !string.IsNullOrEmpty(trace.Tag) ? trace.Tag : trace.DeviceId;
        string valueStr = trace.ParsedText ?? string.Create(CultureInfo.InvariantCulture, $"{trace.RawBytes.Length} bytes");
        string unit = ResolveUnit(paramName, valueStr, trace.RawBytes);
        var now = DateTime.UtcNow;
        string formattedTime = now.ToLocalTime().ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);
        long generation = Volatile.Read(ref _clearGeneration);

        if (_itemsMap.TryGetValue(paramName, out var existing))
        {
            UpdateExistingTelemetryItem(existing, valueStr, unit, now, formattedTime, generation);
        }
        else
        {
            AddNewTelemetryItem(paramName, valueStr, unit, now, formattedTime, generation);
        }

        return unit;
    }

    private void UpdateExistingTelemetryItem(
        TelemetryItemModel existing,
        string valueStr,
        string unit,
        DateTime now,
        string formattedTime,
        long generation)
    {
        _ = Interlocked.Increment(ref existing.UpdateCount);
        double elapsed = (now - existing.LastReceivedUtc).TotalSeconds;
        double hz = elapsed > 0.001 ? Math.Round(1.0 / elapsed, 1) : existing.FrequencyHz;
        existing.LastReceivedUtc = now;

        DispatchToUi(() =>
        {
            if (Volatile.Read(ref _clearGeneration) != generation)
            {
                return;
            }

            existing.FrequencyHz = hz;
            existing.Value = valueStr;
            if (!string.IsNullOrEmpty(unit))
            {
                existing.Unit = unit;
            }

            existing.LastUpdated = formattedTime;
            if (!string.IsNullOrWhiteSpace(FilterText))
            {
                RefreshFilteredTelemetry();
            }
        });
    }

    private void AddNewTelemetryItem(
        string paramName,
        string valueStr,
        string unit,
        DateTime now,
        string formattedTime,
        long generation)
    {
        var newItem = new TelemetryItemModel
        {
            ParameterName = paramName,
            Value = valueStr,
            Unit = string.IsNullOrEmpty(unit) ? "-" : unit,
            FrequencyHz = 0,
            LastUpdated = formattedTime,
            LastReceivedUtc = now,
            UpdateCount = 1
        };

        if (_itemsMap.TryAdd(paramName, newItem))
        {
            DispatchToUi(() =>
            {
                if (Volatile.Read(ref _clearGeneration) != generation)
                {
                    return;
                }

                if (_itemsMap.TryGetValue(paramName, out var current) && ReferenceEquals(current, newItem))
                {
                    TelemetryItems.Add(newItem);
                    if (MatchesFilter(newItem))
                    {
                        FilteredTelemetryItems.Add(newItem);
                    }
                }
            });
        }
    }

    partial void OnFilterTextChanged(string value)
    {
        DispatchToUi(RefreshFilteredTelemetry);
    }

    private void RefreshFilteredTelemetry()
    {
        FilteredTelemetryItems.Clear();
        foreach (var item in TelemetryItems)
        {
            if (MatchesFilter(item))
            {
                FilteredTelemetryItems.Add(item);
            }
        }
    }

    private bool MatchesFilter(TelemetryItemModel item)
    {
        string query = FilterText?.Trim() ?? string.Empty;
        if (query.Length == 0)
        {
            return true;
        }

        return item.ParameterName.Contains(query, StringComparison.OrdinalIgnoreCase)
            || item.Value.Contains(query, StringComparison.OrdinalIgnoreCase)
            || item.Unit.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private string ResolveUnit(string paramName, string valueStr, ReadOnlyMemory<byte> rawBytes)
    {
        if (_knownUnits.TryGetValue(paramName, out var registered) && !string.IsNullOrEmpty(registered))
        {
            return registered;
        }

        if (!rawBytes.IsEmpty && !string.IsNullOrWhiteSpace(valueStr))
        {
            string rawText = Encoding.UTF8.GetString(rawBytes.Span).Trim();
            int idx = rawText.LastIndexOf(valueStr, StringComparison.Ordinal);
            if (idx >= 0)
            {
                string trailing = rawText[(idx + valueStr.Length)..].Trim();
                if (trailing.Length > 0 && trailing.Length <= 16)
                {
                    return trailing;
                }
            }
        }

        return string.Empty;
    }

    private void DispatchToUi(Action action) => AvaloniaDispatcherHelper.DispatchOrRun(_dispatcher, action);

    [RelayCommand]
    public void ClearTelemetry()
    {
        Interlocked.Increment(ref _clearGeneration);
        _itemsMap.Clear();
        DispatchToUi(() =>
        {
            TelemetryItems.Clear();
            FilteredTelemetryItems.Clear();
        });
    }

    [RelayCommand]
    public void TogglePause()
    {
        IsPaused = !IsPaused;
    }

    public void Dispose()
    {
        RawLogStream.Dispose();
    }
}
