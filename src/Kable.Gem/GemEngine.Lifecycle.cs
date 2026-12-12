namespace Kable.Gem;

using System;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.States;

public sealed partial class GemEngine
{
    public async Task StartAsync(CancellationToken ct = default)
    {
        ThrowIfDisposed();
        if (_started)
        {
            return;
        }

        _ = await Spooling.InitializeAsync(ct).ConfigureAwait(false);

        lock (_lifecycleSync)
        {
            if (_started)
            {
                return;
            }

            _lifetimeCts?.Dispose();
            _lifetimeCts = new CancellationTokenSource();
            _routerAttachment?.Dispose();
            _routerAttachment = Router.Attach(_transport, _lifetimeCts.Token);
            _transport.SelectedChanged += OnTransportSelectedChanged;
            _started = true;
        }

        State.EnableComm();
        if (_options.DefaultControlState == GemControlState.OnlineLocal)
        {
            State.GoLocal();
        }
        else if (_options.DefaultControlState == GemControlState.OnlineRemote)
        {
            State.GoRemote();
        }

        await _transport.StartAsync(ct).ConfigureAwait(false);

        if (_transport.IsSelected)
        {
            State.OnTransportSelected();
            if (_options.Dialect.AutoInitiateS1F13)
            {
                StartEstablishCommLoop();
            }
        }
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        if (!_started)
        {
            return;
        }

        CancellationTokenSource? lifetimeCts;
        CancellationTokenSource? establishCts;
        Task? establishTask;

        lock (_lifecycleSync)
        {
            if (!_started)
            {
                return;
            }

            _started = false;
            _transport.SelectedChanged -= OnTransportSelectedChanged;
            lifetimeCts = _lifetimeCts;
            establishCts = _establishCommCts;
            establishTask = _establishCommTask;
            _establishCommTask = null;
        }

        if (establishCts is not null)
        {
            await establishCts.CancelAsync().ConfigureAwait(false);
        }

        if (lifetimeCts is not null)
        {
            await lifetimeCts.CancelAsync().ConfigureAwait(false);
        }

        Spooling.CancelActiveTransmit();

        await Trace.StopAllAsync(CancellationToken.None).ConfigureAwait(false);

        if (establishTask is not null)
        {
            try
            {
                await establishTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        await Spooling.WaitForTransmitIdleAsync(CancellationToken.None).ConfigureAwait(false);

        lock (_lifecycleSync)
        {
            _establishCommCts?.Dispose();
            _establishCommCts = null;
            _lifetimeCts?.Dispose();
            _lifetimeCts = null;
            _routerAttachment?.Dispose();
            _routerAttachment = null;
        }

        await _transport.StopAsync(ct).ConfigureAwait(false);
        State.DisableComm();
    }

    [SuppressMessage(
        "IDisposableAnalyzers.Correctness",
        "IDISP007:Don't dispose injected",
        Justification = "Disposes transport and spool store only when owned by this GemEngine instance.")]
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            await StopAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
        }

        await Trace.DisposeAsync().ConfigureAwait(false);
        await Spooling.DisposeAsync().ConfigureAwait(false);

        if (_ownsSpoolStore)
        {
            await _spoolStore.DisposeAsync().ConfigureAwait(false);
        }

        if (_ownsTransport)
        {
            await _transport.DisposeAsync().ConfigureAwait(false);
        }
    }

    private void OnTransportSelectedChanged(object? sender, bool selected)
    {
        if (selected)
        {
            State.OnTransportSelected();
            if (_options.Dialect.AutoInitiateS1F13)
            {
                StartEstablishCommLoop();
            }
        }
        else
        {
            CancelEstablishCommLoop();
            State.OnTransportDisconnected();
        }
    }
}
