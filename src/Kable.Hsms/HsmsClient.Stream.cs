namespace Kable.Hsms;

using System;
using System.Threading;
using System.Threading.Tasks;
using Kable.Engine;
using Kable.Exceptions;
using Kable.Hsms.Protocol;
using Microsoft.Extensions.Logging;

public sealed partial class HsmsClient
{
    private async Task SelectCoreAsync(IDeviceSession<HsmsMessage> session, CancellationToken ct)
    {
        var req = HsmsMessage.CreateSelectRequest(NextSystemBytes(), _options.SessionId);
        TimeSpan selectTimeout = _options.T7NotSelectedTimeout > TimeSpan.Zero
            ? (_options.T6ControlTimeout > TimeSpan.Zero && _options.T6ControlTimeout < _options.T7NotSelectedTimeout
                ? _options.T6ControlTimeout
                : _options.T7NotSelectedTimeout)
            : _options.T6ControlTimeout;

        HsmsMessage rsp;
        try
        {
            rsp = await RequestWithTimeProviderTimeoutAsync(session, req, selectTimeout, ct).ConfigureAwait(false);
        }
        catch (DeviceTimeoutException ex)
        {
            NotifyProtocolError(
                HsmsProtocolErrorKind.NotSelectedTimeoutT7,
                $"HSMS Select.req did not complete within {selectTimeout.TotalMilliseconds:F0} ms.",
                req.Header);
            throw new HsmsException(
                $"HSMS T7 not-selected timeout ({selectTimeout.TotalMilliseconds:F0} ms) expired.",
                ex,
                HsmsSType.SelectReq);
        }

        if (rsp.Header.SType == HsmsSType.RejectReq)
        {
            throw new HsmsException(
                $"HSMS Select.req rejected (reason={rsp.Header.RejectReason}).",
                HsmsSType.RejectReq,
                rejectReason: rsp.Header.RejectReason);
        }

        if (rsp.Header.SType != HsmsSType.SelectRsp)
        {
            throw new HsmsException($"Unexpected HSMS SType {rsp.Header.SType} in response to Select.req.", rsp.Header.SType);
        }

        if (rsp.Header.SelectStatus != 0)
        {
            throw new HsmsException(
                $"HSMS Select.rsp failed with status {rsp.Header.SelectStatus}.",
                HsmsSType.SelectRsp,
                selectStatus: rsp.Header.SelectStatus);
        }

        _isSelected = true;
    }

    private async Task SendLinktestCoreAsync(IDeviceSession<HsmsMessage> session, CancellationToken ct)
    {
        var request = HsmsMessage.CreateLinktestRequest(NextSystemBytes());
        var reply = await RequestWithTimeProviderTimeoutAsync(session, request, _options.T6ControlTimeout, ct).ConfigureAwait(false);

        if (reply.Header.SType == HsmsSType.RejectReq)
        {
            throw new HsmsException(
                $"HSMS Linktest rejected (reason={reply.Header.RejectReason}).",
                HsmsSType.RejectReq,
                rejectReason: reply.Header.RejectReason);
        }

        if (reply.Header.SType != HsmsSType.LinktestRsp)
        {
            throw new HsmsException($"Unexpected HSMS SType {reply.Header.SType} in response to Linktest.req.", reply.Header.SType);
        }
    }

    private void StartStreamConsumer(IDeviceSession<HsmsMessage> session)
    {
        if (_streamTask != null && !_streamTask.IsCompleted)
        {
            return;
        }

        _streamCts?.Dispose();
        _streamCts = new CancellationTokenSource();
        var token = _streamCts.Token;
        _streamTask = Task.Run(() => ConsumeStreamAsync(session, token), token);
    }

    private async Task ConsumeStreamAsync(IDeviceSession<HsmsMessage> session, CancellationToken ct)
    {
        try
        {
            await foreach (var message in session.Stream.WithCancellation(ct).ConfigureAwait(false))
            {
                await HandleInboundAutonomousAsync(session, message, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Normal shutdown
        }
        catch (DeviceDisconnectedException ex)
        {
            if (_logger is not null)
            {
                LogInboundStreamDisconnected(_logger, ex);
            }
        }
        catch (Exception ex)
        {
            if (_logger is not null)
            {
                LogInboundStreamFaulted(_logger, ex);
            }
        }
        finally
        {
            _isSelected = false;
            RecordDisconnectedTimestamp();
            await CancelAndClearWatchdogsAsync().ConfigureAwait(false);
        }
    }

    private async Task HandleInboundAutonomousAsync(IDeviceSession<HsmsMessage> session, HsmsMessage message, CancellationToken ct)
    {
        var header = message.Header;

        if (header.PType != HsmsHeader.Secs2PType)
        {
            await RejectUnexpectedAsync(
                session, header.PType, reasonCode: 2, header,
                HsmsProtocolErrorKind.UnsupportedPType, $"Unsupported HSMS PType 0x{header.PType:X2}.", ct).ConfigureAwait(false);
            return;
        }

        if (!Enum.IsDefined(header.SType))
        {
            await RejectUnexpectedAsync(
                session, (byte)header.SType, reasonCode: 1, header,
                HsmsProtocolErrorKind.UnknownSType, $"Unknown HSMS SType 0x{(byte)header.SType:X2}.", ct).ConfigureAwait(false);
            return;
        }

        switch (header.SType)
        {
            case HsmsSType.DataMessage:
                await HandleInboundDataMessageAsync(session, message, header, ct).ConfigureAwait(false);
                break;

            case HsmsSType.LinktestReq:
                if (_options.AutoReplyLinktest)
                {
                    await session.SendAsync(HsmsMessage.CreateLinktestResponse(header.SystemBytes, header.SessionId), ct).ConfigureAwait(false);
                }
                break;

            case HsmsSType.SelectReq:
            case HsmsSType.DeselectReq:
            case HsmsSType.SeparateReq:
                await HandleInboundSessionControlAsync(session, header, ct).ConfigureAwait(false);
                break;

            case HsmsSType.RejectReq:
                NotifyProtocolError(
                    HsmsProtocolErrorKind.RejectedByPeer,
                    $"Peer sent Reject.req (reason={header.RejectReason}).",
                    header,
                    header.RejectReason);
                break;
        }
    }

    private async Task HandleInboundDataMessageAsync(IDeviceSession<HsmsMessage> session, HsmsMessage message, HsmsHeader header, CancellationToken ct)
    {
        if (!_isSelected)
        {
            await RejectUnexpectedAsync(
                session, (byte)HsmsSType.DataMessage, reasonCode: 4, header,
                HsmsProtocolErrorKind.UnexpectedDataWhileNotSelected,
                $"Received DataMessage S{header.Stream}F{header.Function} while session is not selected.", ct).ConfigureAwait(false);
            return;
        }

        try
        {
            PrimaryMessageReceived?.Invoke(this, message);
        }
        catch (Exception ex)
        {
            if (_logger is not null)
            {
                LogSubscriberException(_logger, ex, message);
            }
        }
    }

    private async Task HandleInboundSessionControlAsync(IDeviceSession<HsmsMessage> session, HsmsHeader header, CancellationToken ct)
    {
        switch (header.SType)
        {
            case HsmsSType.SelectReq:
                byte status = _isSelected ? (byte)1 : (byte)0;
                await session.SendAsync(HsmsMessage.CreateSelectResponse(header.SystemBytes, status, header.SessionId), ct).ConfigureAwait(false);
                _isSelected = true;
                await CancelT7WatchdogAsync().ConfigureAwait(false);
                StartLinktestLoop(session);
                break;

            case HsmsSType.DeselectReq:
                await session.SendAsync(HsmsMessage.CreateDeselectResponse(header.SystemBytes, 0, header.SessionId), ct).ConfigureAwait(false);
                _isSelected = false;
                await CancelLinktestLoopAsync().ConfigureAwait(false);
                await StartT7WatchdogAsync(session).ConfigureAwait(false);
                break;

            case HsmsSType.SeparateReq:
                _isSelected = false;
                await CancelLinktestLoopAsync().ConfigureAwait(false);
                break;
        }
    }

    private async Task RejectUnexpectedAsync(
        IDeviceSession<HsmsMessage> session,
        byte headerByte2,
        byte reasonCode,
        HsmsHeader offendingHeader,
        HsmsProtocolErrorKind kind,
        string errorMessage,
        CancellationToken ct)
    {
        if (_options.AutoRejectUnexpected && session.IsConnected)
        {
            var reject = HsmsMessage.CreateRejectRequest(headerByte2, reasonCode, offendingHeader.SystemBytes, offendingHeader.SessionId);
            await session.SendAsync(reject, ct).ConfigureAwait(false);
        }

        NotifyProtocolError(kind, errorMessage, offendingHeader, reasonCode);
    }

    private async Task OnDisconnectingAsync(IDeviceSession<HsmsMessage> session, CancellationToken ct)
    {
        bool wasSelected = _isSelected;
        _isSelected = false;

        if (wasSelected && session.IsConnected)
        {
            try
            {
                await session.SendAsync(HsmsMessage.CreateSeparateRequest(NextSystemBytes(), _options.SessionId), ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is DeviceDisconnectedException or OperationCanceledException)
            {
                if (_logger is not null)
                {
                    LogSeparateSkipped(_logger, ex);
                }
            }
        }

        await StopBackgroundLoopsAsync().ConfigureAwait(false);
        RecordDisconnectedTimestamp();
    }

    private IDeviceSession<HsmsMessage> RequireSession()
        => _lifecycle.RequireSession("HSMS session is not connected. Call ConnectAsync() first.");

    private uint NextSystemBytes() => unchecked((uint)Interlocked.Increment(ref _nextSystemBytes));

    [LoggerMessage(Level = LogLevel.Debug, Message = "HSMS inbound stream ended due to disconnect.")]
    private static partial void LogInboundStreamDisconnected(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "HSMS inbound stream faulted.")]
    private static partial void LogInboundStreamFaulted(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Unhandled exception in PrimaryMessageReceived subscriber for {Message}.")]
    private static partial void LogSubscriberException(ILogger logger, Exception ex, HsmsMessage message);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Connection closed before Separate.req could be sent.")]
    private static partial void LogSeparateSkipped(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Debug, Message = "HSMS stream consumer stopped.")]
    private static partial void LogStreamConsumerStopped(ILogger logger, Exception ex);
}
