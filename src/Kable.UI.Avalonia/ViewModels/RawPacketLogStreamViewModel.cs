using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kable.Core;
using Kable.Observability;
using Kable.UI.Avalonia.Services;

namespace Kable.UI.Avalonia.ViewModels;

public sealed partial class RawPacketLogStreamViewModel : ObservableObject, ICommObserver, IPacketLogViewModel, IDisposable
{
    private readonly Dispatcher? _dispatcher;
    private readonly int _maxLogCount;
    private readonly int _maxPendingCount;
    private readonly IPacketLogExportService _logExportService;
    private readonly ConcurrentQueue<PacketDisplayModel> _pendingPackets = new();
    private readonly DispatcherTimer? _flushTimer;
    private int _pendingCount;
    private int _isPausedSnapshot;
    private string _filterSnapshot = string.Empty;
    private int _disposed;

    [ObservableProperty]
    private bool _isPaused;

    [ObservableProperty]
    private string _filterText = string.Empty;

    [ObservableProperty]
    private PacketDisplayModel? _selectedPacket;

    [ObservableProperty]
    private string _statusMessage = "Ready";

    [ObservableProperty]
    private DeviceConnectionState _connectionState = DeviceConnectionState.Disconnected;

    [ObservableProperty]
    private string _rttText = "- ms";

    [ObservableProperty]
    private string _packetCounterText = "TX: 0 / RX: 0";

    [ObservableProperty]
    private string _errorRateText = "Err: 0.0%";

    [ObservableProperty]
    private string _stateBadgeColor = "#94A3B8";

    public ObservableCollection<PacketDisplayModel> Packets { get; } = new();

    public ChannelReader<PacketTraceRecord> CommandStream => throw new NotSupportedException();
    public ChannelReader<PacketTraceRecord> PeriodicStream => throw new NotSupportedException();
    public ChannelReader<PacketTraceRecord> AlarmStream => throw new NotSupportedException();

    public RawPacketLogStreamViewModel(Dispatcher? dispatcher = null, int maxLogCount = 1000)
        : this(dispatcher, maxLogCount, AvaloniaPacketLogExportService.Instance)
    {
    }

    public RawPacketLogStreamViewModel(Dispatcher? dispatcher, int maxLogCount, IPacketLogExportService? logExportService)
    {
        _dispatcher = dispatcher;
        _maxLogCount = Math.Max(1, maxLogCount);
        _maxPendingCount = Math.Max(_maxLogCount * 2, 2048);
        _logExportService = logExportService ?? AvaloniaPacketLogExportService.Instance;

        if (Application.Current is not null)
        {
            try
            {
                _flushTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Background, (_, _) => FlushPending());
                _flushTimer.Start();
            }
            catch (InvalidOperationException)
            {
                _flushTimer = null;
            }
        }
    }

    partial void OnIsPausedChanged(bool value) => Volatile.Write(ref _isPausedSnapshot, value ? 1 : 0);

    partial void OnFilterTextChanged(string value) => Volatile.Write(ref _filterSnapshot, value ?? string.Empty);

    public void OnPacketTrace(in PacketTraceRecord trace)
    {
        if (Volatile.Read(ref _disposed) != 0 || Volatile.Read(ref _isPausedSnapshot) != 0)
        {
            return;
        }

        var raw = trace.RawBytes.ToArray();
        string ascii = PacketDisplayFactory.FormatAsciiPreview(in trace, raw);
        string filter = Volatile.Read(ref _filterSnapshot);

        if (filter.Length > 0 &&
            !ascii.Contains(filter, StringComparison.OrdinalIgnoreCase) &&
            !trace.DeviceId.Contains(filter, StringComparison.OrdinalIgnoreCase) &&
            !trace.Tag.Contains(filter, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var model = PacketDisplayFactory.Create(in trace, raw, ascii);

        _pendingPackets.Enqueue(model);
        if (Interlocked.Increment(ref _pendingCount) > _maxPendingCount && _pendingPackets.TryDequeue(out _))
        {
            Interlocked.Decrement(ref _pendingCount);
        }
    }

    public void FlushPending()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        var target = AvaloniaDispatcherHelper.ResolveDefaultDispatcher(_dispatcher);
        if (target is not null)
        {
            try
            {
                if (!target.CheckAccess())
                {
                    AvaloniaDispatcherHelper.DispatchAsync(target, FlushPending);
                    return;
                }
            }
            catch (InvalidOperationException)
            {
            }
        }

        if (_pendingPackets.IsEmpty)
        {
            return;
        }

        var batch = new List<PacketDisplayModel>();
        while (_pendingPackets.TryDequeue(out var item))
        {
            Interlocked.Decrement(ref _pendingCount);
            batch.Add(item);
        }

        if (batch.Count == 0)
        {
            return;
        }

        if (batch.Count >= _maxLogCount)
        {
            Packets.Clear();
            for (int i = batch.Count - 1; i >= batch.Count - _maxLogCount; i--)
            {
                Packets.Add(batch[i]);
            }

            return;
        }

        int overflow = Packets.Count + batch.Count - _maxLogCount;
        for (int i = 0; i < overflow && Packets.Count > 0; i++)
        {
            Packets.RemoveAt(Packets.Count - 1);
        }

        for (int i = 0; i < batch.Count; i++)
        {
            Packets.Insert(0, batch[i]);
        }
    }

    public void UpdateHealthMetrics(CommHealthMetrics metrics)
    {
        void Apply()
        {
            ConnectionState = metrics.State;
            RttText = metrics.LastRttMs > 0 ? string.Create(CultureInfo.InvariantCulture, $"{metrics.LastRttMs:F1} ms (avg {metrics.AvgRttMs:F1})") : "- ms";
            PacketCounterText = string.Create(CultureInfo.InvariantCulture, $"TX: {metrics.TotalTxPackets:N0} / RX: {metrics.TotalRxPackets:N0}");
            ErrorRateText = string.Create(CultureInfo.InvariantCulture, $"Err: {metrics.ErrorRatePercentage:F2}% ({metrics.ErrorPackets:N0})");

            StateBadgeColor = metrics.State switch
            {
                DeviceConnectionState.Connected => "#34C759",
                DeviceConnectionState.Simulated => "#FF9F0A",
                DeviceConnectionState.Connecting => "#0071E3",
                DeviceConnectionState.Faulted => "#FF3B30",
                _ => "#94A3B8"
            };
        }

        AvaloniaDispatcherHelper.DispatchOrRun(_dispatcher, Apply);
    }

    [RelayCommand]
    public void ClearLogs()
    {
        while (_pendingPackets.TryDequeue(out _))
        {
            Interlocked.Decrement(ref _pendingCount);
        }

        AvaloniaDispatcherHelper.DispatchOrRun(_dispatcher, () =>
        {
            Packets.Clear();
            SelectedPacket = null;
            StatusMessage = "Logs cleared";
        });
    }

    [RelayCommand]
    public void TogglePause()
    {
        IsPaused = !IsPaused;
        StatusMessage = IsPaused ? "Streaming Paused" : "Streaming Active";
    }

    [RelayCommand]
    public async Task ExportToFileAsync(CancellationToken cancellationToken = default)
    {
        FlushPending();
        try
        {
            string? savedPath = await _logExportService.ExportPacketsWithDialogAsync(
                Packets,
                "Export Packet Stream Logs",
                "Kable_PacketStream",
                "Kable Hardware Packet Trace History Log",
                cancellationToken);

            if (!string.IsNullOrEmpty(savedPath))
            {
                StatusMessage = string.Create(CultureInfo.InvariantCulture, $"Saved {Packets.Count} packets to {Path.GetFileName(savedPath)}");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException)
        {
            Debug.WriteLine($"[RawPacketLogStreamViewModel] ExportToFileAsync failed: {ex.Message}");
            StatusMessage = $"Export Failed: {ex.Message}";
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (_flushTimer is { } timer)
        {
            AvaloniaDispatcherHelper.DispatchOrRun(_dispatcher, () =>
            {
                try
                {
                    timer.Stop();
                }
                catch (InvalidOperationException)
                {
                }
            });
        }
    }
}
