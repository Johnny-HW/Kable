namespace Kable.Hsms.HsmsGs;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Kable.Hsms.Protocol;

internal sealed class HsmsGsMessageDispatcher
{
    private readonly HsmsGsOptions _options;
    private readonly ConcurrentDictionary<ushort, HsmsGsSessionHandle> _sessions;
    private readonly HashSet<ushort>? _allowedSessionIds;
    private readonly HsmsGsPendingTracker _pendingControl;
    private readonly HsmsGsWatchdogs _watchdogs;
    private readonly Func<ushort, HsmsGsSessionHandle> _getOrAddSession;
    private readonly Func<HsmsMessage, CancellationToken, Task> _sendMessageAsync;
    private readonly Action<HsmsGsSessionHandle, string> _onSelected;
    private readonly Action<HsmsGsSessionHandle, string> _onDeselected;
    private readonly Action<string> _onSeparated;
    private readonly Action<HsmsProtocolErrorKind, string, HsmsHeader?, byte?> _onProtocolError;

    public HsmsGsMessageDispatcher(
        HsmsGsOptions options,
        ConcurrentDictionary<ushort, HsmsGsSessionHandle> sessions,
        HashSet<ushort>? allowedSessionIds,
        HsmsGsPendingTracker pendingControl,
        HsmsGsWatchdogs watchdogs,
        Func<ushort, HsmsGsSessionHandle> getOrAddSession,
        Func<HsmsMessage, CancellationToken, Task> sendMessageAsync,
        Action<HsmsGsSessionHandle, string> onSelected,
        Action<HsmsGsSessionHandle, string> onDeselected,
        Action<string> onSeparated,
        Action<HsmsProtocolErrorKind, string, HsmsHeader?, byte?> onProtocolError)
    {
        _options = options;
        _sessions = sessions;
        _allowedSessionIds = allowedSessionIds;
        _pendingControl = pendingControl;
        _watchdogs = watchdogs;
        _getOrAddSession = getOrAddSession;
        _sendMessageAsync = sendMessageAsync;
        _onSelected = onSelected;
        _onDeselected = onDeselected;
        _onSeparated = onSeparated;
        _onProtocolError = onProtocolError;
    }

    public async ValueTask<bool> DispatchAsync(HsmsMessage message, CancellationToken ct)
    {
        var header = message.Header;
        if (header.PType != HsmsHeader.Secs2PType)
        {
            await RejectUnexpectedAsync(
                header.PType,
                reasonCode: 2,
                header,
                HsmsProtocolErrorKind.UnsupportedPType,
                string.Create(CultureInfo.InvariantCulture, $"Unsupported HSMS PType 0x{header.PType:X2}."),
                ct).ConfigureAwait(false);
            return true;
        }

        if (!Enum.IsDefined(header.SType))
        {
            await RejectUnexpectedAsync(
                (byte)header.SType,
                reasonCode: 1,
                header,
                HsmsProtocolErrorKind.UnknownSType,
                string.Create(CultureInfo.InvariantCulture, $"Unknown HSMS SType 0x{(byte)header.SType:X2}."),
                ct).ConfigureAwait(false);
            return true;
        }

        switch (header.SType)
        {
            case HsmsSType.SelectReq:
                await HandleSelectReqAsync(header, ct).ConfigureAwait(false);
                return true;

            case HsmsSType.DeselectReq:
                await HandleDeselectReqAsync(header, ct).ConfigureAwait(false);
                return true;

            case HsmsSType.LinktestReq:
                if (_options.AutoReplyLinktest)
                {
                    await _sendMessageAsync(
                        HsmsMessage.CreateLinktestResponse(header.SystemBytes, header.SessionId),
                        ct).ConfigureAwait(false);
                }

                return true;

            case HsmsSType.SelectRsp:
            case HsmsSType.DeselectRsp:
            case HsmsSType.LinktestRsp:
                _pendingControl.TryComplete(message);
                return true;

            case HsmsSType.SeparateReq:
                _onSeparated("HSMS-GS Separate.req received");
                return false;

            case HsmsSType.RejectReq:
                HandleRejectReq(header);
                return true;

            case HsmsSType.DataMessage:
                await HandleDataMessageAsync(message, header, ct).ConfigureAwait(false);
                return true;

            default:
                return true;
        }
    }

    private async ValueTask HandleSelectReqAsync(HsmsHeader header, CancellationToken ct)
    {
        bool knownSession = _sessions.ContainsKey(header.SessionId);
        bool allowed = (_allowedSessionIds is null || _allowedSessionIds.Contains(header.SessionId))
            && (knownSession || _options.AllowDynamicSessions);

        if (!allowed)
        {
            await _sendMessageAsync(
                HsmsMessage.CreateSelectResponse(header.SystemBytes, selectStatus: 3, header.SessionId),
                ct).ConfigureAwait(false);
            return;
        }

        var handle = _getOrAddSession(header.SessionId);
        bool selectedNow = handle.TryMarkSelected();
        byte status = selectedNow ? (byte)0 : (byte)1;
        await _sendMessageAsync(
            HsmsMessage.CreateSelectResponse(header.SystemBytes, status, header.SessionId),
            ct).ConfigureAwait(false);

        if (selectedNow)
        {
            _watchdogs.RefreshSelectionState();
            _onSelected(handle, "HSMS-GS Select.req");
        }
    }

    private async ValueTask HandleDeselectReqAsync(HsmsHeader header, CancellationToken ct)
    {
        if (_sessions.TryGetValue(header.SessionId, out var handle) && handle.TryMarkDeselected())
        {
            await _sendMessageAsync(
                HsmsMessage.CreateDeselectResponse(header.SystemBytes, 0, header.SessionId),
                ct).ConfigureAwait(false);
            handle.FailAllPending(
                string.Create(CultureInfo.InvariantCulture, $"HSMS-GS session {header.SessionId} deselected."));
            _watchdogs.RefreshSelectionState();
            _onDeselected(handle, "HSMS-GS Deselect.req");
            return;
        }

        await _sendMessageAsync(
            HsmsMessage.CreateDeselectResponse(header.SystemBytes, 1, header.SessionId),
            ct).ConfigureAwait(false);
    }

    private async ValueTask HandleDataMessageAsync(HsmsMessage message, HsmsHeader header, CancellationToken ct)
    {
        if (!_sessions.TryGetValue(header.SessionId, out var handle) || !handle.IsSelected)
        {
            await RejectUnexpectedAsync(
                (byte)HsmsSType.DataMessage,
                reasonCode: 4,
                header,
                HsmsProtocolErrorKind.UnexpectedDataWhileNotSelected,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Received DataMessage S{header.Stream}F{header.Function} for unselected SessionId {header.SessionId}."),
                ct).ConfigureAwait(false);
            return;
        }

        handle.DispatchInboundDataMessage(message);
    }

    private void HandleRejectReq(HsmsHeader header)
    {
        var ex = new HsmsException(
            string.Create(CultureInfo.InvariantCulture, $"HSMS-GS message rejected by peer (reason={header.RejectReason})."),
            HsmsSType.RejectReq,
            rejectReason: header.RejectReason);

        if (!_pendingControl.TryFail(header.SystemBytes, ex)
            && _sessions.TryGetValue(header.SessionId, out var handle))
        {
            handle.TryFailPending(header.SystemBytes, ex);
        }

        _onProtocolError(
            HsmsProtocolErrorKind.RejectedByPeer,
            string.Create(CultureInfo.InvariantCulture, $"Peer sent Reject.req (reason={header.RejectReason})."),
            header,
            header.RejectReason);
    }

    private async ValueTask RejectUnexpectedAsync(
        byte headerByte2,
        byte reasonCode,
        HsmsHeader offendingHeader,
        HsmsProtocolErrorKind kind,
        string errorMessage,
        CancellationToken ct)
    {
        if (_options.AutoRejectUnexpected)
        {
            var reject = HsmsMessage.CreateRejectRequest(
                headerByte2,
                reasonCode,
                offendingHeader.SystemBytes,
                offendingHeader.SessionId);
            await _sendMessageAsync(reject, ct).ConfigureAwait(false);
        }

        _onProtocolError(kind, errorMessage, offendingHeader, reasonCode);
    }
}
