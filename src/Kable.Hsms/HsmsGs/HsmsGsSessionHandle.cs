namespace Kable.Hsms.HsmsGs;

using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Kable.Exceptions;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;
using Microsoft.Extensions.Logging;

/// <summary>
/// Logical SEMI E37.2 HSMS-GS session handle multiplexed over a shared <see cref="HsmsGsMultiplexer"/>.
/// Maintains independent Selected state and SystemBytes correlation per <see cref="SessionId"/>.
/// </summary>
public sealed class HsmsGsSessionHandle
{
    private readonly HsmsGsMultiplexer _multiplexer;
    private readonly TimeSpan _t3Timeout;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger? _logger;
    private readonly HsmsGsPendingTracker _pendingTracker = new();
    private int _isSelected;

    public ushort SessionId { get; }
    public bool IsSelected => Volatile.Read(ref _isSelected) != 0 && _multiplexer.IsRunning;

    public event EventHandler<HsmsMessage>? PrimaryMessageReceived;
    public event EventHandler<bool>? SelectedChanged;

    internal HsmsGsSessionHandle(
        ushort sessionId,
        HsmsGsMultiplexer multiplexer,
        TimeSpan t3Timeout,
        TimeProvider timeProvider,
        ILogger? logger)
    {
        SessionId = sessionId;
        _multiplexer = multiplexer;
        _t3Timeout = t3Timeout;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public Task SelectAsync(CancellationToken ct = default)
        => _multiplexer.SelectSessionAsync(this, ct);

    public Task DeselectAsync(CancellationToken ct = default)
        => _multiplexer.DeselectSessionAsync(this, ct);

    public async Task<HsmsMessage?> SendPrimaryAsync(
        byte stream,
        byte function,
        SecsItem? body = null,
        bool replyExpected = true,
        CancellationToken ct = default)
    {
        if ((function & 1) == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(function), "Primary SECS-II message function must be odd and non-zero.");
        }

        if (!IsSelected)
        {
            throw new HsmsException(
                string.Create(CultureInfo.InvariantCulture, $"HSMS-GS session {SessionId} is not selected."));
        }

        uint systemBytes = _multiplexer.NextSystemBytes();
        var request = HsmsMessage.CreateData(SessionId, stream, function, replyExpected, systemBytes, body);

        if (!replyExpected)
        {
            await _multiplexer.SendMessageAsync(request, ct).ConfigureAwait(false);
            return null;
        }

        var tcs = _pendingTracker.Register(systemBytes);
        if (!IsSelected)
        {
            _pendingTracker.Remove(systemBytes, tcs);
            throw new DeviceDisconnectedException(
                string.Create(CultureInfo.InvariantCulture, $"HSMS-GS session {SessionId} is not selected."));
        }

        try
        {
            await _multiplexer.SendMessageAsync(request, ct).ConfigureAwait(false);
            string cmd = string.Create(CultureInfo.InvariantCulture, $"S{stream}F{function}");
            var reply = await _pendingTracker.AwaitWithTimeoutAsync(
                systemBytes,
                tcs,
                _t3Timeout,
                cmd,
                _timeProvider,
                ct).ConfigureAwait(false);

            if (reply.Header.SType == HsmsSType.RejectReq)
            {
                throw new HsmsException(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"HSMS-GS S{stream}F{function} rejected (reason={reply.Header.RejectReason})."),
                    HsmsSType.RejectReq,
                    rejectReason: reply.Header.RejectReason);
            }

            if (reply.Header.SType != HsmsSType.DataMessage)
            {
                throw new HsmsException(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Unexpected HSMS SType {reply.Header.SType} in reply to S{stream}F{function}."),
                    reply.Header.SType);
            }

            return reply;
        }
        catch
        {
            _pendingTracker.Remove(systemBytes, tcs);
            throw;
        }
    }

    public async Task ReplyAsync(HsmsMessage primary, SecsItem? body = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(primary);
        if (primary.Header.SType != HsmsSType.DataMessage || (primary.Header.Function & 1) == 0)
        {
            throw new ArgumentException("Can only reply to a primary SECS-II DataMessage.", nameof(primary));
        }

        if (primary.Header.SessionId != SessionId)
        {
            throw new ArgumentException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Primary message belongs to SessionId {primary.Header.SessionId}, not {SessionId}."),
                nameof(primary));
        }

        if (!IsSelected)
        {
            throw new HsmsException(
                string.Create(CultureInfo.InvariantCulture, $"HSMS-GS session {SessionId} is not selected."));
        }

        byte replyFunction = unchecked((byte)(primary.Header.Function + 1));
        var reply = HsmsMessage.CreateData(
            SessionId,
            primary.Header.Stream,
            replyFunction,
            replyExpected: false,
            primary.Header.SystemBytes,
            body);

        await _multiplexer.SendMessageAsync(reply, ct).ConfigureAwait(false);
    }

    public Task SendS9ErrorAsync(byte s9Function, HsmsHeader offendingHeader, CancellationToken ct = default)
    {
        if ((s9Function & 1) == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(s9Function), "SECS-II S9Fx function must be odd and non-zero.");
        }

        if (!IsSelected)
        {
            throw new HsmsException(
                string.Create(CultureInfo.InvariantCulture, $"HSMS-GS session {SessionId} is not selected."));
        }

        var s9 = HsmsMessage.CreateS9Error(SessionId, s9Function, offendingHeader, _multiplexer.NextSystemBytes());
        return _multiplexer.SendMessageAsync(s9, ct);
    }

    internal bool TryMarkSelected()
        => Interlocked.CompareExchange(ref _isSelected, 1, 0) == 0;

    internal bool TryMarkDeselected()
        => Interlocked.CompareExchange(ref _isSelected, 0, 1) == 1;

    internal void NotifySelectedChanged(bool isSelected)
        => SelectedChanged?.Invoke(this, isSelected);

    internal void DispatchInboundDataMessage(HsmsMessage message)
    {
        var header = message.Header;
        if ((header.Function & 1) == 1 && header.Function != 0)
        {
            try
            {
                PrimaryMessageReceived?.Invoke(this, message);
            }
            catch (Exception ex)
            {
                if (_logger is not null)
                {
                    HsmsGsLog.SubscriberException(_logger, ex, SessionId, message);
                }
            }

            return;
        }

        if ((header.Function & 1) == 0 && !_pendingTracker.TryComplete(message) && _logger is not null)
        {
            HsmsGsLog.UnmatchedSecondary(_logger, SessionId, message);
        }
    }

    internal bool TryFailPending(uint systemBytes, Exception exception)
        => _pendingTracker.TryFail(systemBytes, exception);

    internal void FailAllPending(string reason)
        => _pendingTracker.FailAll(reason);
}
