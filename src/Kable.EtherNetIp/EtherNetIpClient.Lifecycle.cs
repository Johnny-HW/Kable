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
                if (_options.AutoRegisterSession && _sessionHandle == 0)
                {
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
                }

                if (_options.UseConnectedMessaging && _connectedSession == null)
                {
                    await OpenConnectedSessionAsync(token).ConfigureAwait(false);
                }
            },
            onConnectFailedAsync: () =>
            {
                _connectedSession = null;
                _sessionHandle = 0;
                return Task.CompletedTask;
            },
            ct);
    }

    public Task DisconnectAsync(CancellationToken ct = default)
        => _lifecycle.DisconnectAsync(OnDisconnectingAsync, ct);

    public ValueTask DisposeAsync()
        => _lifecycle.DisposeAsync(OnDisconnectingAsync);

    public async Task OpenConnectedSessionAsync(CancellationToken ct = default)
    {
        if (_connectedSession != null)
        {
            return;
        }

        uint connSeq = unchecked((uint)Interlocked.Increment(ref _nextConnectionId));
        uint oToTId = 0x2000_0000u + connSeq;
        uint tToOId = 0x3000_0000u + connSeq;
        ushort serial = unchecked((ushort)connSeq);
        const ushort vendorId = 0x1337;
        const uint originatorSerial = 0x1234_5678u;

        byte service = _options.MaxConnectionSize > CipConnectionManager.StandardConnectionThreshold
            ? (byte)CipServiceCode.LargeForwardOpen
            : (byte)CipServiceCode.ForwardOpen;

        byte[] openReq = CipConnectionManager.BuildForwardOpenRequest(
            oToTId,
            tToOId,
            serial,
            vendorId,
            originatorSerial,
            _options.ConnectionRpi,
            _options.MaxConnectionSize,
            _options.RoutePath ?? ReadOnlySpan<byte>.Empty);

        var reply = await SendCipPayloadAsync(
            openReq,
            service,
            CipProtocol.ConnectionManagerClassId,
            instanceId: 1,
            allowRouteWrap: false,
            allowPartialTransfer: false,
            ct).ConfigureAwait(false);

        _connectedSession = CipConnectionManager.ParseForwardOpenReply(reply);
        Interlocked.Exchange(ref _sequenceCount, 0);
    }

    public async Task CloseConnectedSessionAsync(CancellationToken ct = default)
    {
        var conn = _connectedSession;
        _connectedSession = null;
        if (conn == null || !IsConnected)
        {
            return;
        }

        byte[] closeReq = CipConnectionManager.BuildForwardCloseRequest(
            conn.ConnectionSerialNumber,
            conn.OriginatorVendorId,
            conn.OriginatorSerialNumber,
            _options.RoutePath ?? ReadOnlySpan<byte>.Empty);

        await SendCipPayloadAsync(
            closeReq,
            (byte)CipServiceCode.ForwardClose,
            CipProtocol.ConnectionManagerClassId,
            instanceId: 1,
            allowRouteWrap: false,
            allowPartialTransfer: false,
            ct).ConfigureAwait(false);
    }

    private async Task OnDisconnectingAsync(IDeviceSession<EipFrame> session, CancellationToken ct)
    {
        if (_connectedSession != null && session.IsConnected)
        {
            try
            {
                await CloseConnectedSessionAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is DeviceDisconnectedException or OperationCanceledException or EtherNetIpException)
            {
                _connectedSession = null;
            }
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
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "EtherNet/IP session registered: 0x{SessionHandle:X8}")]
    private static partial void LogSessionRegistered(ILogger logger, uint sessionHandle);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Connection closed before UnregisterSession could be sent.")]
    private static partial void LogUnregisterSkipped(ILogger logger, Exception ex);
}
