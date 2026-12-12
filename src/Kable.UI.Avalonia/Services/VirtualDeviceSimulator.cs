using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Threading;
using Kable.UI.Avalonia.Models;
using Kable.UI.Avalonia.ViewModels;

namespace Kable.UI.Avalonia.Services;

public sealed class VirtualDeviceSimulator : IDisposable, IAsyncDisposable
{
    private readonly CommTerminalViewModel _terminal;
    private readonly Func<IEnumerable<PacketCatalogItem>> _catalogProvider;
    private readonly Func<string> _deviceIdProvider;
    private readonly Dispatcher? _catalogDispatcher;
    private readonly object _gate = new();
    private double _speedMultiplier = 1.0;

    private CancellationTokenSource? _cts;
    private Task? _simulationTask;

    public bool IsRunning
    {
        get
        {
            lock (_gate)
            {
                return _cts is not null && !_cts.IsCancellationRequested;
            }
        }
    }

    public double SpeedMultiplier
    {
        get => Volatile.Read(ref _speedMultiplier);
        set => Volatile.Write(ref _speedMultiplier, Math.Clamp(double.IsFinite(value) ? value : 1.0, 0.1, 10.0));
    }

    public event Action<bool>? StateChanged;

    public VirtualDeviceSimulator(
        CommTerminalViewModel terminal,
        Func<IEnumerable<PacketCatalogItem>> catalogProvider,
        Func<string> deviceIdProvider)
        : this(terminal, catalogProvider, deviceIdProvider, Application.Current is not null ? Dispatcher.UIThread : null)
    {
    }

    public VirtualDeviceSimulator(
        CommTerminalViewModel terminal,
        Func<IEnumerable<PacketCatalogItem>> catalogProvider,
        Func<string> deviceIdProvider,
        Dispatcher? catalogDispatcher)
    {
        _terminal = terminal ?? throw new ArgumentNullException(nameof(terminal));
        _catalogProvider = catalogProvider ?? throw new ArgumentNullException(nameof(catalogProvider));
        _deviceIdProvider = deviceIdProvider ?? throw new ArgumentNullException(nameof(deviceIdProvider));
        _catalogDispatcher = catalogDispatcher;
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_cts is not null && !_cts.IsCancellationRequested)
            {
                return;
            }

            _cts?.Dispose();
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            _simulationTask = Task.Run(() => RunSimulationLoopAsync(token), CancellationToken.None);
        }

        StateChanged?.Invoke(true);
    }

    public void Stop()
    {
        CancellationTokenSource? cts;
        lock (_gate)
        {
            if (_cts is null)
            {
                return;
            }

            cts = _cts;
        }

        try { cts.Cancel(); }
        catch (ObjectDisposedException) { }
        StateChanged?.Invoke(false);
    }

    public async Task StopAsync()
    {
        Task? running;
        CancellationTokenSource? cts;
        lock (_gate)
        {
            if (_cts is null && _simulationTask is null)
            {
                return;
            }

            cts = _cts;
            running = _simulationTask;
        }

        if (cts is not null)
        {
            try { await cts.CancelAsync(); }
            catch (ObjectDisposedException) { }
        }

        if (running is not null)
        {
            try { await running; }
            catch (OperationCanceledException) { }
        }

        lock (_gate)
        {
            if (ReferenceEquals(_cts, cts))
            {
                _cts?.Dispose();
                _cts = null;
                _simulationTask = null;
            }
        }

        StateChanged?.Invoke(false);
    }

    public void Toggle()
    {
        if (IsRunning) Stop();
        else Start();
    }

    private async Task<PacketCatalogItem[]> SnapshotCatalogAsync(CancellationToken token)
    {
        if (_catalogDispatcher is not null && Application.Current is not null && !_catalogDispatcher.CheckAccess())
        {
            try
            {
                return await _catalogDispatcher.InvokeAsync(
                    () => _catalogProvider().ToArray(),
                    DispatcherPriority.Background,
                    token);
            }
            catch (OperationCanceledException) { return []; }
            catch (InvalidOperationException) { return []; }
        }

        return _catalogProvider().ToArray();
    }

    private async Task RunSimulationLoopAsync(CancellationToken token)
    {
        var itemLastSent = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        while (!token.IsCancellationRequested)
        {
            var now = DateTime.UtcNow;
            double speed = SpeedMultiplier;
            string deviceId = _deviceIdProvider();
            var catalog = await SnapshotCatalogAsync(token);

            VirtualTelemetryEmitter.EmitDueTelemetryItems(_terminal, catalog, itemLastSent, now, speed, deviceId, token);
            if (!token.IsCancellationRequested)
            {
                VirtualTelemetryEmitter.MaybeEmitSpontaneousAlarm(_terminal, now, deviceId);
            }

            int tickMs = Math.Clamp((int)Math.Round(100.0 / speed), 20, 250);
            try { await Task.Delay(tickMs, token); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) when (token.IsCancellationRequested) { break; }
        }
    }

    public void Dispose()
    {
        Stop();
        lock (_gate)
        {
            _cts?.Dispose();
            _cts = null;
            _simulationTask = null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
    }
}
