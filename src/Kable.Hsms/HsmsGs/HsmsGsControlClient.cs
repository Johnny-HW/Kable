namespace Kable.Hsms.HsmsGs;

using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Kable.Hsms.Protocol;

internal sealed class HsmsGsControlClient
{
    private readonly HsmsGsOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly HsmsGsPendingTracker _pendingControl;
    private readonly Func<uint> _nextSystemBytes;
    private readonly Func<HsmsMessage, CancellationToken, Task> _sendMessageAsync;

    public HsmsGsControlClient(
        HsmsGsOptions options,
        TimeProvider timeProvider,
        HsmsGsPendingTracker pendingControl,
        Func<uint> nextSystemBytes,
        Func<HsmsMessage, CancellationToken, Task> sendMessageAsync)
    {
        _options = options;
        _timeProvider = timeProvider;
        _pendingControl = pendingControl;
        _nextSystemBytes = nextSystemBytes;
        _sendMessageAsync = sendMessageAsync;
    }

    public async Task<bool> SelectSessionAsync(HsmsGsSessionHandle handle, CancellationToken ct)
    {
        var req = HsmsMessage.CreateSelectRequest(_nextSystemBytes(), handle.SessionId);
        var rsp = await SendControlRequestAsync(req, "Select.req", ct).ConfigureAwait(false);

        if (rsp.Header.SType != HsmsSType.SelectRsp)
        {
            throw new HsmsException(
                string.Create(CultureInfo.InvariantCulture, $"Unexpected SType {rsp.Header.SType} in response to Select.req."),
                rsp.Header.SType);
        }

        if (rsp.Header.SelectStatus != 0)
        {
            throw new HsmsException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"HSMS-GS Select.rsp for SessionId {handle.SessionId} failed with status {rsp.Header.SelectStatus}."),
                HsmsSType.SelectRsp,
                selectStatus: rsp.Header.SelectStatus);
        }

        return handle.TryMarkSelected();
    }

    public async Task<bool> DeselectSessionAsync(HsmsGsSessionHandle handle, CancellationToken ct)
    {
        var req = HsmsMessage.CreateDeselectRequest(_nextSystemBytes(), handle.SessionId);
        var rsp = await SendControlRequestAsync(req, "Deselect.req", ct).ConfigureAwait(false);

        if (rsp.Header.SType != HsmsSType.DeselectRsp)
        {
            throw new HsmsException(
                string.Create(CultureInfo.InvariantCulture, $"Unexpected SType {rsp.Header.SType} in response to Deselect.req."),
                rsp.Header.SType);
        }

        if (rsp.Header.SelectStatus != 0)
        {
            throw new HsmsException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"HSMS-GS Deselect.rsp for SessionId {handle.SessionId} failed with status {rsp.Header.SelectStatus}."),
                HsmsSType.DeselectRsp,
                selectStatus: rsp.Header.SelectStatus);
        }

        return handle.TryMarkDeselected();
    }

    public async Task LinktestAsync(CancellationToken ct)
    {
        var request = HsmsMessage.CreateLinktestRequest(_nextSystemBytes(), HsmsHeader.ControlSessionId);
        var reply = await SendControlRequestAsync(request, "Linktest.req", ct).ConfigureAwait(false);
        if (reply.Header.SType != HsmsSType.LinktestRsp)
        {
            throw new HsmsException(
                string.Create(CultureInfo.InvariantCulture, $"Unexpected SType {reply.Header.SType} in response to Linktest.req."),
                reply.Header.SType);
        }
    }

    private async Task<HsmsMessage> SendControlRequestAsync(HsmsMessage request, string command, CancellationToken ct)
    {
        uint systemBytes = request.Header.SystemBytes;
        var tcs = _pendingControl.Register(systemBytes);
        try
        {
            await _sendMessageAsync(request, ct).ConfigureAwait(false);
            var reply = await _pendingControl.AwaitWithTimeoutAsync(
                systemBytes,
                tcs,
                _options.T6ControlTimeout,
                command,
                _timeProvider,
                ct).ConfigureAwait(false);

            if (reply.Header.SType == HsmsSType.RejectReq)
            {
                throw new HsmsException(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"HSMS-GS {command} rejected (reason={reply.Header.RejectReason})."),
                    HsmsSType.RejectReq,
                    rejectReason: reply.Header.RejectReason);
            }

            return reply;
        }
        catch
        {
            _pendingControl.Remove(systemBytes, tcs);
            throw;
        }
    }
}
