namespace Kable.Hsms;

using System;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Kable.Builder;
using Kable.Core;
using Kable.Hsms.Codecs;
using Kable.Hsms.Protocol;
using Kable.Transports;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

/// <summary>
/// Passive (equipment/listener) SEMI E37 HSMS-SS server built on <see cref="KableServerBuilder{TMessage}"/>.
/// </summary>
public sealed partial class HsmsServer : IAsyncDisposable
{
    private readonly IKableServer<HsmsMessage> _server;
    private readonly HsmsOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<HsmsServer>? _logger;
    private readonly HsmsServerSessionCoordinator _sessions = new();
    private readonly ConditionalWeakTable<HsmsMessage, IServerSession<HsmsMessage>> _replyTargets = new();
    private int _nextSystemBytes;
    private int _disposed;

    public int Port { get; }
    public bool IsRunning => _server.IsRunning;
    public int ActiveSessionCount => _server.ActiveSessionCount;
    public bool HasSelectedSession => _sessions.HasSelectedSession;

    public event EventHandler<HsmsServerMessageEventArgs>? PrimaryMessageReceived;
    public event EventHandler<ServerSessionEventArgs<HsmsMessage>>? SessionSelected;
    public event EventHandler<ServerSessionEventArgs<HsmsMessage>>? SessionDisconnected;
    public event EventHandler<HsmsProtocolErrorEventArgs>? ProtocolError;
    public Action<HsmsProtocolErrorEventArgs>? OnProtocolError { get; set; }

    public HsmsServer(IOptions<HsmsOptions> options, ILogger<HsmsServer>? logger = null)
        : this((options ?? throw new ArgumentNullException(nameof(options))).Value, logger) { }

    public HsmsServer(HsmsOptions options, ILogger<HsmsServer>? logger = null)
        : this(options, logger, listener: null) { }

    public HsmsServer(IConnectionListener listener, HsmsOptions options, ILogger<HsmsServer>? logger = null)
        : this(options, logger, listener ?? throw new ArgumentNullException(nameof(listener))) { }

    [SuppressMessage(
        "Reliability",
        "CA2000:Dispose objects before losing scope",
        Justification = "Ownership transfers to KableServer via WithListener.")]
    private HsmsServer(HsmsOptions options, ILogger<HsmsServer>? logger, IConnectionListener? listener)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _timeProvider = options.TimeProvider ?? TimeProvider.System;
        _logger = logger;

        IConnectionListener activeListener = listener ?? CreateTcpListener(options);
        try
        {
            Port = activeListener is TcpConnectionListener tcp && tcp.LocalEndPoint is IPEndPoint ep ? ep.Port : options.Port;
            var guardedListener = new HsmsT8ConnectionListener(
                activeListener,
                _options,
                _timeProvider,
                message => NotifyProtocolError(HsmsProtocolErrorKind.IntercharacterTimeoutT8, message));
            _server = new KableServerBuilder<HsmsMessage>()
                .WithListener(guardedListener)
                .UseCodec(() => new HsmsCodec(_options.MaxMessageSize, _options.T8NetworkIntercharacterTimeout, _timeProvider))
                .Build();
        }
        catch
        {
            if (listener is null) activeListener.Stop();
            throw;
        }

        _server.ClientConnected += OnClientConnected;
        _server.ClientDisconnected += OnClientDisconnected;
        _server.MessageReceived += OnServerMessageReceived;
    }

    public Task StartAsync(CancellationToken ct = default) => _server.StartAsync(ct);

    public Task StopAsync(TimeSpan timeout = default, CancellationToken ct = default) => _server.StopAsync(timeout, ct);

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _server.ClientConnected -= OnClientConnected;
        _server.ClientDisconnected -= OnClientDisconnected;
        _server.MessageReceived -= OnServerMessageReceived;

        foreach (var connectionId in _sessions.GetConnectionIds())
        {
            RemoveAndDisposeSession(connectionId, "HSMS server disposed");
        }

        await _server.DisposeAsync().ConfigureAwait(false);
    }

    private void OnClientConnected(object? sender, ServerSessionEventArgs<HsmsMessage> args)
    {
        var state = new HsmsServerSessionState(
            args.Session, _options, _timeProvider, NextSystemBytes, DispatchSessionMessageAsync, NotifyProtocolError);
        _sessions.Add(state);
    }

    private void OnClientDisconnected(object? sender, ServerSessionEventArgs<HsmsMessage> args)
    {
        string reason = string.IsNullOrEmpty(args.Reason) ? "TCP disconnected" : args.Reason;
        RemoveAndDisposeSession(args.Session.ConnectionId, reason);
    }

    private void RemoveAndDisposeSession(string connectionId, string reason)
    {
        IServerSession<HsmsMessage>? session = _sessions.RemoveAndDeselect(connectionId, out bool wasSelected);
        if (session is not null && wasSelected)
        {
            NotifySessionEvent(SessionDisconnected, session, reason);
        }
    }

    private void OnServerMessageReceived(object? sender, ServerMessageReceivedEventArgs<HsmsMessage> args)
    {
        if (_sessions.TryGet(args.Session.ConnectionId, out var state) && state is not null) state.TryEnqueue(args.Message);
    }

    private async ValueTask DispatchSessionMessageAsync(HsmsServerSessionState state, HsmsMessage message, CancellationToken ct)
    {
        var header = message.Header;
        var session = state.Session;

        if (header.PType != HsmsHeader.Secs2PType)
        {
            await RejectUnexpectedAsync(session, header.PType, 2, header, HsmsProtocolErrorKind.UnsupportedPType,
                $"Unsupported HSMS PType 0x{header.PType:X2}.", ct).ConfigureAwait(false);
            return;
        }

        if (!Enum.IsDefined(header.SType))
        {
            await RejectUnexpectedAsync(session, (byte)header.SType, 1, header, HsmsProtocolErrorKind.UnknownSType,
                $"Unknown HSMS SType 0x{(byte)header.SType:X2}.", ct).ConfigureAwait(false);
            return;
        }

        switch (header.SType)
        {
            case HsmsSType.SelectReq:
                await DispatchSelectRequestAsync(state, session, header, ct).ConfigureAwait(false);
                break;

            case HsmsSType.DeselectReq:
                await DispatchDeselectRequestAsync(state, session, header, ct).ConfigureAwait(false);
                break;

            case HsmsSType.LinktestReq:
                if (_options.AutoReplyLinktest)
                    await session.SendAsync(HsmsMessage.CreateLinktestResponse(header.SystemBytes, header.SessionId), ct).ConfigureAwait(false);
                break;

            case HsmsSType.LinktestRsp:
                state.TryCompletePendingLinktest(message);
                break;

            case HsmsSType.SeparateReq:
                if (_sessions.Deselect(state, restartT7: false))
                    NotifySessionEvent(SessionDisconnected, session, "HSMS Separate.req received");
                session.Disconnect("HSMS Separate.req received");
                break;

            case HsmsSType.RejectReq:
                state.TryFailPending(header.SystemBytes, new HsmsException(
                    $"HSMS message rejected by peer (reason={header.RejectReason}).",
                    HsmsSType.RejectReq, rejectReason: header.RejectReason));
                NotifyProtocolError(HsmsProtocolErrorKind.RejectedByPeer,
                    $"Peer sent Reject.req (reason={header.RejectReason}).", header, header.RejectReason);
                break;

            case HsmsSType.DataMessage:
                await DispatchDataMessageAsync(state, session, message, header, ct).ConfigureAwait(false);
                break;
        }
    }

    private async ValueTask DispatchSelectRequestAsync(
        HsmsServerSessionState state, IServerSession<HsmsMessage> session, HsmsHeader header, CancellationToken ct)
    {
        bool selectedNow = _sessions.TrySelect(state, _options.SingleSelectedSession);
        byte selectStatus = selectedNow ? (byte)0 : (byte)1;
        try
        {
            await session.SendAsync(HsmsMessage.CreateSelectResponse(header.SystemBytes, selectStatus, header.SessionId), ct).ConfigureAwait(false);
        }
        catch
        {
            if (selectedNow) _sessions.Deselect(state, restartT7: false);
            throw;
        }

        if (selectedNow) NotifySessionEvent(SessionSelected, session, "HSMS Select.req");
    }

    private async ValueTask DispatchDeselectRequestAsync(
        HsmsServerSessionState state, IServerSession<HsmsMessage> session, HsmsHeader header, CancellationToken ct)
    {
        bool wasSelected = _sessions.Deselect(state, restartT7: true);
        byte deselectStatus = wasSelected ? (byte)0 : (byte)1;
        await session.SendAsync(HsmsMessage.CreateDeselectResponse(header.SystemBytes, deselectStatus, header.SessionId), ct).ConfigureAwait(false);
        if (wasSelected) NotifySessionEvent(SessionDisconnected, session, "HSMS Deselect.req received");
    }

    private async ValueTask DispatchDataMessageAsync(
        HsmsServerSessionState state, IServerSession<HsmsMessage> session, HsmsMessage message, HsmsHeader header, CancellationToken ct)
    {
        if (!state.IsSelected)
        {
            await RejectUnexpectedAsync(session, (byte)HsmsSType.DataMessage, 4, header,
                HsmsProtocolErrorKind.UnexpectedDataWhileNotSelected,
                $"Received DataMessage S{header.Stream}F{header.Function} while server session is not selected.", ct).ConfigureAwait(false);
            return;
        }

        if ((header.Function & 1) == 1 && header.Function != 0)
        {
            _replyTargets.AddOrUpdate(message, session);
            try
            {
                PrimaryMessageReceived?.Invoke(this, new HsmsServerMessageEventArgs(session, message));
            }
            catch (Exception ex)
            {
                if (_logger is not null) LogServerSubscriberException(_logger, ex, message);
            }
        }
        else if ((header.Function & 1) == 0 && !state.TryCompletePending(message) && _logger is not null)
        {
            LogUnmatchedSecondaryMessage(_logger, message);
        }
    }

    private static TcpConnectionListener CreateTcpListener(HsmsOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        IPAddress address = string.IsNullOrWhiteSpace(options.Host) || string.Equals(options.Host, "localhost", StringComparison.OrdinalIgnoreCase)
            ? IPAddress.Loopback
            : IPAddress.TryParse(options.Host, out var parsed)
                ? parsed
                : IPAddress.Any;
        return new TcpConnectionListener(address, options.Port);
    }

    private void NotifySessionEvent(
        EventHandler<ServerSessionEventArgs<HsmsMessage>>? handler,
        IServerSession<HsmsMessage> session,
        string reason)
    {
        try
        {
            handler?.Invoke(this, new ServerSessionEventArgs<HsmsMessage>(session, reason));
        }
        catch (Exception ex)
        {
            if (_logger is not null) LogSessionEventSubscriberException(_logger, ex, session.ConnectionId);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Unhandled exception in HsmsServer PrimaryMessageReceived subscriber for {Message}.")]
    private static partial void LogServerSubscriberException(ILogger logger, Exception ex, HsmsMessage message);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Unhandled exception in HsmsServer session lifecycle subscriber for {ConnectionId}.")]
    private static partial void LogSessionEventSubscriberException(ILogger logger, Exception ex, string connectionId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Ignoring unmatched HSMS secondary message {Message}.")]
    private static partial void LogUnmatchedSecondaryMessage(ILogger logger, HsmsMessage message);
}
