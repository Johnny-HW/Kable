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
        var rsp = await session.RequestAsync<HsmsMessage>(req, _options.T6ControlTimeout, ct).ConfigureAwait(false);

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
        }
    }

    private async Task HandleInboundAutonomousAsync(IDeviceSession<HsmsMessage> session, HsmsMessage message, CancellationToken ct)
    {
        switch (message.Header.SType)
        {
            case HsmsSType.DataMessage:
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
                break;

            case HsmsSType.LinktestReq:
                if (_options.AutoReplyLinktest)
                {
                    var rsp = HsmsMessage.CreateLinktestResponse(message.Header.SystemBytes, message.Header.SessionId);
                    await session.SendAsync(rsp, ct).ConfigureAwait(false);
                }
                break;

            case HsmsSType.SelectReq:
                byte status = _isSelected ? (byte)1 : (byte)0;
                await session.SendAsync(HsmsMessage.CreateSelectResponse(message.Header.SystemBytes, status, message.Header.SessionId), ct).ConfigureAwait(false);
                _isSelected = true;
                break;

            case HsmsSType.DeselectReq:
                await session.SendAsync(HsmsMessage.CreateDeselectResponse(message.Header.SystemBytes, 0, message.Header.SessionId), ct).ConfigureAwait(false);
                _isSelected = false;
                break;

            case HsmsSType.SeparateReq:
                _isSelected = false;
                break;
        }
    }

    private async Task DisconnectCoreAsync(CancellationToken ct)
    {
        var session = _session;
        if (session == null)
        {
            _isSelected = false;
            return;
        }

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

        await session.StopAsync().ConfigureAwait(false);
        await StopStreamConsumerAsync().ConfigureAwait(false);

        if (_sessionFactory != null)
        {
            await session.DisposeAsync().ConfigureAwait(false);
            _session = null;
        }
    }

    private async Task StopStreamConsumerAsync()
    {
        if (_streamCts != null)
        {
            await _streamCts.CancelAsync().ConfigureAwait(false);
        }

        if (_streamTask != null)
        {
            try
            {
                await _streamTask.ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or DeviceDisconnectedException)
            {
                if (_logger is not null)
                {
                    LogStreamConsumerStopped(_logger, ex);
                }
            }
            _streamTask = null;
        }

        _streamCts?.Dispose();
        _streamCts = null;
    }

    private IDeviceSession<HsmsMessage> RequireSession()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        return _session ?? throw new DeviceDisconnectedException("HSMS session is not connected. Call ConnectAsync() first.");
    }

    private uint NextSystemBytes() => unchecked((uint)Interlocked.Increment(ref _nextSystemBytes));

    [LoggerMessage(Level = LogLevel.Debug, Message = "Ignoring disconnect failure during HsmsClient disposal.")]
    private static partial void LogDisposalDisconnectIgnored(ILogger logger, Exception ex);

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
