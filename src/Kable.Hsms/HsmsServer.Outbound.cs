namespace Kable.Hsms;

using System;
using System.Threading;
using System.Threading.Tasks;
using Kable.Core;
using Kable.Exceptions;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;

public sealed partial class HsmsServer
{
    public Task<HsmsMessage?> SendPrimaryAsync(
        byte stream,
        byte function,
        SecsItem? body = null,
        bool replyExpected = true,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ValidatePrimaryFunction(function);
        var state = RequireSelectedSession();
        return SendPrimaryCoreAsync(state, stream, function, body, replyExpected, ct);
    }

    public Task<HsmsMessage?> SendPrimaryAsync(
        IServerSession<HsmsMessage> session,
        byte stream,
        byte function,
        SecsItem? body = null,
        bool replyExpected = true,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ct.ThrowIfCancellationRequested();
        ValidatePrimaryFunction(function);
        var state = RequireSelectedSession(session);
        return SendPrimaryCoreAsync(state, stream, function, body, replyExpected, ct);
    }

    public Task ReplyAsync(HsmsMessage primary, SecsItem? body = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(primary);
        if (!_replyTargets.TryGetValue(primary, out var session))
        {
            throw new InvalidOperationException("No originating HSMS server session was found for the specified primary message.");
        }

        return ReplyAsync(session, primary, body, ct);
    }

    public async Task ReplyAsync(IServerSession<HsmsMessage> session, HsmsMessage primary, SecsItem? body = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(primary);

        if (primary.Header.SType != HsmsSType.DataMessage || (primary.Header.Function & 1) == 0)
        {
            throw new ArgumentException("Can only reply to a primary SECS-II DataMessage.", nameof(primary));
        }

        byte replyFunction = unchecked((byte)(primary.Header.Function + 1));
        var reply = HsmsMessage.CreateData(
            primary.Header.SessionId,
            primary.Header.Stream,
            replyFunction,
            replyExpected: false,
            primary.Header.SystemBytes,
            body);

        await SendToSessionAsync(session, reply, ct).ConfigureAwait(false);
    }

    public Task SendS9ErrorAsync(HsmsMessage offendingPrimary, byte s9Function, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(offendingPrimary);
        if (!_replyTargets.TryGetValue(offendingPrimary, out var session))
        {
            throw new InvalidOperationException("No originating HSMS server session was found for the specified primary message.");
        }

        return SendS9ErrorAsync(session, s9Function, offendingPrimary.Header, ct);
    }

    public async Task SendS9ErrorAsync(IServerSession<HsmsMessage> session, byte s9Function, HsmsHeader offendingHeader, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        if ((s9Function & 1) == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(s9Function), "SECS-II S9Fx function must be odd and non-zero.");
        }

        var s9 = HsmsMessage.CreateS9Error(_options.SessionId, s9Function, offendingHeader, NextSystemBytes());
        await SendToSessionAsync(session, s9, ct).ConfigureAwait(false);
    }

    private async Task<HsmsMessage?> SendPrimaryCoreAsync(
        HsmsServerSessionState state,
        byte stream,
        byte function,
        SecsItem? body,
        bool replyExpected,
        CancellationToken ct)
    {
        uint systemBytes = NextSystemBytes();
        var request = HsmsMessage.CreateData(_options.SessionId, stream, function, replyExpected, systemBytes, body);

        if (!replyExpected)
        {
            await SendToSessionAsync(state.Session, request, ct).ConfigureAwait(false);
            return null;
        }

        var tcs = new TaskCompletionSource<HsmsMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!state.TryRegisterPending(systemBytes, tcs))
        {
            throw new DeviceDisconnectedException($"HSMS server session {state.Session.ConnectionId} is not selected or disconnected.");
        }

        try
        {
            await SendToSessionAsync(state.Session, request, ct).ConfigureAwait(false);
        }
        catch
        {
            state.TryRemovePending(systemBytes, tcs);
            throw;
        }

        return await AwaitPendingReplyAsync(state, systemBytes, tcs, stream, function, ct).ConfigureAwait(false);
    }

    private async Task<HsmsMessage> AwaitPendingReplyAsync(
        HsmsServerSessionState state,
        uint systemBytes,
        TaskCompletionSource<HsmsMessage> tcs,
        byte stream,
        byte function,
        CancellationToken ct)
    {
        CancellationTokenRegistration ctr = ct.CanBeCanceled
            ? ct.Register(
                static s =>
                {
                    var ctx = (PendingCancelState)s!;
                    ctx.State.TryCancelPending(ctx.SystemBytes, ctx.Tcs, ctx.Token);
                },
                new PendingCancelState(state, systemBytes, tcs, ct))
            : default;

        try
        {
            TimeSpan timeout = _options.T3ReplyTimeout;
            if (timeout <= TimeSpan.Zero)
            {
                return await tcs.Task.ConfigureAwait(false);
            }

            var timer = _timeProvider.CreateTimer(
                static s =>
                {
                    var ctx = (PendingTimeoutState)s!;
                    ctx.State.TryFailPending(
                        ctx.SystemBytes,
                        ctx.Tcs,
                        new DeviceTimeoutException(ctx.Command, ctx.Timeout));
                },
                new PendingTimeoutState(state, systemBytes, tcs, $"S{stream}F{function}", timeout),
                timeout,
                Timeout.InfiniteTimeSpan);

            try
            {
                return await tcs.Task.ConfigureAwait(false);
            }
            finally
            {
                await timer.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            await ctr.DisposeAsync().ConfigureAwait(false);
            state.TryRemovePending(systemBytes, tcs);
        }
    }

    private HsmsServerSessionState RequireSelectedSession()
    {
        foreach (var kvp in _sessions)
        {
            var state = kvp.Value;
            if (state.IsSelected && state.Session.IsConnected)
            {
                return state;
            }
        }

        throw new DeviceDisconnectedException("No selected HSMS server session is available.");
    }

    private HsmsServerSessionState RequireSelectedSession(IServerSession<HsmsMessage> session)
    {
        if (!_sessions.TryGetValue(session.ConnectionId, out var state)
            || !ReferenceEquals(state.Session, session)
            || !state.Session.IsConnected)
        {
            throw new DeviceDisconnectedException($"HSMS server session {session.ConnectionId} is not connected.");
        }

        if (!state.IsSelected)
        {
            throw new HsmsException($"HSMS server session {session.ConnectionId} is not selected.");
        }

        return state;
    }

    private static async Task SendToSessionAsync(IServerSession<HsmsMessage> session, HsmsMessage message, CancellationToken ct)
    {
        try
        {
            await session.SendAsync(message, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            throw new DeviceDisconnectedException($"HSMS server session {session.ConnectionId} is disconnected.", ex);
        }
    }

    private static void ValidatePrimaryFunction(byte function)
    {
        if ((function & 1) == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(function), "Primary SECS-II message function must be odd and non-zero.");
        }
    }

    private async Task RejectUnexpectedAsync(
        IServerSession<HsmsMessage> session,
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

    private void NotifyProtocolError(
        HsmsProtocolErrorKind kind,
        string message,
        HsmsHeader? offendingHeader = null,
        byte? rejectReason = null)
    {
        var args = new HsmsProtocolErrorEventArgs(kind, message, offendingHeader, rejectReason);
        OnProtocolError?.Invoke(args);
        ProtocolError?.Invoke(this, args);
    }

    private uint NextSystemBytes() => unchecked((uint)Interlocked.Increment(ref _nextSystemBytes));

    private sealed record PendingTimeoutState(
        HsmsServerSessionState State,
        uint SystemBytes,
        TaskCompletionSource<HsmsMessage> Tcs,
        string Command,
        TimeSpan Timeout);

    private sealed record PendingCancelState(
        HsmsServerSessionState State,
        uint SystemBytes,
        TaskCompletionSource<HsmsMessage> Tcs,
        CancellationToken Token);
}
