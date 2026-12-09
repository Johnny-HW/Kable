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
        await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            _session ??= _sessionFactory?.Invoke()
                ?? throw new InvalidOperationException("No XGT session is available.");

            if (!_session.IsConnected)
            {
                await _session.StartAsync(ct).ConfigureAwait(false);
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

        await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            await DisconnectCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public ValueTask DisposeAsync()
    {
        Task disposeTask;
        lock (_disposeSync)
        {
            Interlocked.Exchange(ref _disposed, 1);
            disposeTask = _disposeTask ??= DisposeCoreAsync();
        }

        return new ValueTask(disposeTask);
    }

    private async Task DisposeCoreAsync()
    {
        await _lifecycleGate.WaitAsync().ConfigureAwait(false);
        try
        {
            try
            {
                await DisconnectCoreAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is DeviceDisconnectedException or OperationCanceledException)
            {
                if (_logger is not null)
                {
                    LogDisposalDisconnectIgnored(_logger, ex);
                }
            }
            finally
            {
                if (_session != null)
                {
                    await _session.DisposeAsync().ConfigureAwait(false);
                    _session = null;
                }
            }
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    private async Task DisconnectCoreAsync()
    {
        var session = _session;
        if (session == null)
        {
            return;
        }

        await session.StopAsync().ConfigureAwait(false);
        if (_sessionFactory != null)
        {
            await session.DisposeAsync().ConfigureAwait(false);
            _session = null;
        }
    }

    private IDeviceSession<XgtFrame> RequireSession()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        return _session ?? throw new DeviceDisconnectedException("XGT session is not connected. Call ConnectAsync() first.");
    }

    private ushort NextInvokeId() => unchecked((ushort)Interlocked.Increment(ref _nextInvokeId));

    [LoggerMessage(Level = LogLevel.Debug, Message = "Ignoring disconnect failure during XgtClient disposal.")]
    private static partial void LogDisposalDisconnectIgnored(ILogger logger, Exception ex);
}
