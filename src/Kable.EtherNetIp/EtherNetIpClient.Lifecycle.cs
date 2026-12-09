namespace Kable.EtherNetIp;

using System;
using System.Threading;
using System.Threading.Tasks;
using Kable.EtherNetIp.Protocol;
using Kable.Exceptions;
using Microsoft.Extensions.Logging;

public sealed partial class EtherNetIpClient
{
    public async Task ConnectAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            _session ??= _sessionFactory?.Invoke()
                ?? throw new InvalidOperationException("No EtherNet/IP session is available.");

            if (!_session.IsConnected)
            {
                await _session.StartAsync(ct).ConfigureAwait(false);
            }

            if (_options.AutoRegisterSession && _sessionHandle == 0)
            {
                var req = EipFrame.CreateRegisterSession(NextSenderContext());
                var reply = await _session.RequestAsync<EipFrame>(req, DefaultTimeout, ct).ConfigureAwait(false);
                CipProtocol.EnsureEncapsulationSuccess(reply, EipCommand.RegisterSession);

                if (reply.Header.SessionHandle == 0)
                {
                    throw new EtherNetIpException("RegisterSession returned a zero SessionHandle.");
                }

                _sessionHandle = reply.Header.SessionHandle;
                if (_logger is not null)
                {
                    LogSessionRegistered(_logger, _sessionHandle);
                }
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

            await DisconnectCoreAsync(ct).ConfigureAwait(false);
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
                await DisconnectCoreAsync(CancellationToken.None).ConfigureAwait(false);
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

    private async Task DisconnectCoreAsync(CancellationToken ct)
    {
        var session = _session;
        if (session == null)
        {
            _sessionHandle = 0;
            return;
        }

        uint handle = _sessionHandle;
        _sessionHandle = 0;

        if (handle != 0 && session.IsConnected)
        {
            try
            {
                await session.SendAsync(EipFrame.CreateUnregisterSession(handle, NextSenderContext()), ct).ConfigureAwait(false);
            }
            catch (DeviceDisconnectedException ex)
            {
                if (_logger is not null)
                {
                    LogUnregisterSkipped(_logger, ex);
                }
            }
        }

        await session.StopAsync().ConfigureAwait(false);
        if (_sessionFactory != null)
        {
            await session.DisposeAsync().ConfigureAwait(false);
            _session = null;
        }
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "EtherNet/IP session registered: 0x{SessionHandle:X8}")]
    private static partial void LogSessionRegistered(ILogger logger, uint sessionHandle);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Ignoring disconnect failure during EtherNetIpClient disposal.")]
    private static partial void LogDisposalDisconnectIgnored(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Connection closed before UnregisterSession could be sent.")]
    private static partial void LogUnregisterSkipped(ILogger logger, Exception ex);
}
