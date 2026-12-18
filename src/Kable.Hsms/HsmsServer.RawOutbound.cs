namespace Kable.Hsms;

using System;
using System.Threading;
using System.Threading.Tasks;
using Kable.Core;
using Kable.Hsms.Codecs;
using Kable.Hsms.Protocol;

public sealed partial class HsmsServer
{
    public void UpdateTimers(TimeSpan? t3ReplyTimeout = null, TimeSpan? linktestInterval = null)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (t3ReplyTimeout.HasValue && t3ReplyTimeout.Value < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(t3ReplyTimeout), "T3 reply timeout must be non-negative.");
        }

        if (linktestInterval.HasValue && linktestInterval.Value < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(linktestInterval), "Linktest interval must be non-negative.");
        }

        if (t3ReplyTimeout.HasValue)
        {
            _options.T3ReplyTimeout = t3ReplyTimeout.Value;
        }

        if (linktestInterval.HasValue)
        {
            _options.LinktestInterval = linktestInterval.Value;
            _sessions.RestartLinktestTimers();
        }
    }

    public Task<uint> SendRawFrameAsync(
        ReadOnlyMemory<byte> frame,
        bool assignFreshSystemBytes = true,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var state = RequireSelectedSession();
        return SendRawFrameCoreAsync(state, frame, assignFreshSystemBytes, ct);
    }

    public Task<uint> SendRawFrameAsync(
        IServerSession<HsmsMessage> session,
        ReadOnlyMemory<byte> frame,
        bool assignFreshSystemBytes = true,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ct.ThrowIfCancellationRequested();
        var state = RequireSelectedSession(session);
        return SendRawFrameCoreAsync(state, frame, assignFreshSystemBytes, ct);
    }

    public Task<HsmsMessage?> SendAndAwaitReplyAsync(
        ReadOnlyMemory<byte> frame,
        bool assignFreshSystemBytes = true,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var state = RequireSelectedSession();
        return SendRawAndAwaitReplyCoreAsync(state, frame, assignFreshSystemBytes, ct);
    }

    public Task<HsmsMessage?> SendAndAwaitReplyAsync(
        IServerSession<HsmsMessage> session,
        ReadOnlyMemory<byte> frame,
        bool assignFreshSystemBytes = true,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ct.ThrowIfCancellationRequested();
        var state = RequireSelectedSession(session);
        return SendRawAndAwaitReplyCoreAsync(state, frame, assignFreshSystemBytes, ct);
    }

    private async Task<uint> SendRawFrameCoreAsync(
        HsmsServerSessionState state,
        ReadOnlyMemory<byte> frame,
        bool assignFreshSystemBytes,
        CancellationToken ct)
    {
        HsmsMessage message = PrepareRawOutboundMessage(frame, assignFreshSystemBytes, requireDataForReply: false);
        await SendToSessionAsync(state.Session, message, ct).ConfigureAwait(false);
        return message.Header.SystemBytes;
    }

    private Task<HsmsMessage?> SendRawAndAwaitReplyCoreAsync(
        HsmsServerSessionState state,
        ReadOnlyMemory<byte> frame,
        bool assignFreshSystemBytes,
        CancellationToken ct)
    {
        HsmsMessage message = PrepareRawOutboundMessage(frame, assignFreshSystemBytes, requireDataForReply: true);
        return SendOutboundCoreAsync(state, message, message.Header.WBit, ct);
    }

    private HsmsMessage PrepareRawOutboundMessage(
        ReadOnlyMemory<byte> frame,
        bool assignFreshSystemBytes,
        bool requireDataForReply)
    {
        HsmsMessage decoded = HsmsCodec.DecodeFrame(frame.Span, _options.MaxMessageSize);
        if (requireDataForReply && decoded.Header.WBit)
        {
            if (decoded.Header.SType != HsmsSType.DataMessage)
            {
                throw new ArgumentException("Only SECS-II DataMessage frames can await a reply.", nameof(frame));
            }

            ValidatePrimaryFunction(decoded.Header.Function);
        }

        if (!assignFreshSystemBytes)
        {
            return decoded;
        }

        return decoded with { Header = decoded.Header with { SystemBytes = NextSystemBytes() } };
    }
}
