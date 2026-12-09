namespace Kable.EtherNetIp;

using System;
using System.Threading;
using System.Threading.Tasks;
using Kable.Engine;
using Kable.EtherNetIp.Protocol;
using Kable.Exceptions;
using Microsoft.Extensions.Logging;

public sealed partial class EtherNetIpClient
{
    public Task ConnectAsync(CancellationToken ct = default)
    {
        return _lifecycle.ConnectAsync(
            onConnectedAsync: async (session, token) =>
            {
                if (!_options.AutoRegisterSession || _sessionHandle != 0)
                {
                    return;
                }

                var req = EipFrame.CreateRegisterSession(NextSenderContext());
                var reply = await session.RequestAsync<EipFrame>(req, DefaultTimeout, token).ConfigureAwait(false);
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
            },
            onConnectFailedAsync: () =>
            {
                _sessionHandle = 0;
                return Task.CompletedTask;
            },
            ct);
    }

    public Task DisconnectAsync(CancellationToken ct = default)
        => _lifecycle.DisconnectAsync(OnDisconnectingAsync, ct);

    public ValueTask DisposeAsync()
        => _lifecycle.DisposeAsync(OnDisconnectingAsync);

    private async Task OnDisconnectingAsync(IDeviceSession<EipFrame> session, CancellationToken ct)
    {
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
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "EtherNet/IP session registered: 0x{SessionHandle:X8}")]
    private static partial void LogSessionRegistered(ILogger logger, uint sessionHandle);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Connection closed before UnregisterSession could be sent.")]
    private static partial void LogUnregisterSkipped(ILogger logger, Exception ex);
}
