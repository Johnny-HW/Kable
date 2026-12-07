namespace Kable.Xgt;

using System;
using System.Threading;
using System.Threading.Tasks;
using Kable.Engine;
using Kable.Exceptions;
using Kable.Xgt.Protocol;
using Microsoft.Extensions.Logging;

public sealed partial class XgtClient
{
    public async Task ConnectAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await _lifecycleGate.WaitAsync(ct);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            _session ??= _sessionFactory?.Invoke()
                ?? throw new InvalidOperationException("No XGT session is available.");

            if (!_session.IsConnected)
            {
                await _session.StartAsync(ct);
            }
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public async Task DisconnectAsync(CancellationToken ct = default)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        await _lifecycleGate.WaitAsync(ct);
        try
        {
            await DisconnectCoreAsync();
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            await DisconnectCoreAsync();
        }
        catch (Exception ex) when (ex is DeviceDisconnectedException or OperationCanceledException)
        {
            _logger?.LogDebug(ex, "Ignoring disconnect failure during XgtClient disposal.");
        }
        finally
        {
            if (_session != null)
            {
                await _session.DisposeAsync();
                _session = null;
            }
            _lifecycleGate.Dispose();
        }
    }

    private async Task DisconnectCoreAsync()
    {
        var session = _session;
        if (session == null)
        {
            return;
        }

        await session.StopAsync();
        if (_sessionFactory != null)
        {
            await session.DisposeAsync();
            _session = null;
        }
    }

    private IDeviceSession<XgtFrame> RequireSession()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        return _session ?? throw new DeviceDisconnectedException("XGT session is not connected. Call ConnectAsync() first.");
    }

    private ushort NextInvokeId() => unchecked((ushort)Interlocked.Increment(ref _nextInvokeId));
}
