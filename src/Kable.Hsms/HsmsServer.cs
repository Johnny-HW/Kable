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
using Kable.Hsms.Secs2;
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
    private readonly ConcurrentDictionary<string, HsmsServerSessionState> _sessions = new(StringComparer.Ordinal);
    private readonly ConditionalWeakTable<HsmsMessage, IServerSession<HsmsMessage>> _replyTargets = new();
    private int _nextSystemBytes;

    public int Port { get; }
    public bool IsRunning => _server.IsRunning;
    public int ActiveSessionCount => _server.ActiveSessionCount;

    public event EventHandler<HsmsServerMessageEventArgs>? PrimaryMessageReceived;
    public event EventHandler<HsmsProtocolErrorEventArgs>? ProtocolError;
    public Action<HsmsProtocolErrorEventArgs>? OnProtocolError { get; set; }

    public HsmsServer(IOptions<HsmsOptions> options, ILogger<HsmsServer>? logger = null)
        : this((options ?? throw new ArgumentNullException(nameof(options))).Value, logger) { }

    public HsmsServer(HsmsOptions options, ILogger<HsmsServer>? logger = null)
        : this(options, logger, listener: null) { }

    public HsmsServer(IConnectionListener listener, HsmsOptions options, ILogger<HsmsServer>? logger = null)
        : this(options, logger, listener ?? throw new ArgumentNullException(nameof(listener))) { }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "Ownership is transferred to KableServer via WithListener, which disposes the listener.")]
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
            _server = new KableServerBuilder<HsmsMessage>()
                .WithListener(activeListener)
                .UseCodec(() => new HsmsCodec(_options.MaxMessageSize, _options.T8NetworkIntercharacterTimeout, _timeProvider))
                .Build();
        }
        catch
        {
            if (listener is null)
            {
                activeListener.Stop();
            }
            throw;
        }

        _server.ClientConnected += OnClientConnected;
        _server.ClientDisconnected += OnClientDisconnected;
        _server.MessageReceived += OnServerMessageReceived;
    }

    public Task StartAsync(CancellationToken ct = default) => _server.StartAsync(ct);

    public Task StopAsync(TimeSpan timeout = default, CancellationToken ct = default) => _server.StopAsync(timeout, ct);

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

        await session.SendAsync(reply, ct).ConfigureAwait(false);
    }

    public async Task SendS9ErrorAsync(IServerSession<HsmsMessage> session, byte s9Function, HsmsHeader offendingHeader, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        if ((s9Function & 1) == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(s9Function), "SECS-II S9Fx function must be odd and non-zero.");
        }

        var s9 = HsmsMessage.CreateS9Error(_options.SessionId, s9Function, offendingHeader, NextSystemBytes());
        await session.SendAsync(s9, ct).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        _server.ClientConnected -= OnClientConnected;
        _server.ClientDisconnected -= OnClientDisconnected;
        _server.MessageReceived -= OnServerMessageReceived;

        foreach (var kvp in _sessions)
        {
            if (_sessions.TryRemove(kvp.Key, out var state))
            {
                state.Dispose();
            }
        }

        await _server.DisposeAsync().ConfigureAwait(false);
    }

    private void OnClientConnected(object? sender, ServerSessionEventArgs<HsmsMessage> args)
    {
        var state = new HsmsServerSessionState(
            args.Session,
            _options,
            _timeProvider,
            DispatchSessionMessageAsync,
            NotifyProtocolError);
        _sessions[args.Session.ConnectionId] = state;
    }

    private void OnClientDisconnected(object? sender, ServerSessionEventArgs<HsmsMessage> args)
    {
        if (_sessions.TryRemove(args.Session.ConnectionId, out var state))
        {
            state.Dispose();
        }
    }

    private void OnServerMessageReceived(object? sender, ServerMessageReceivedEventArgs<HsmsMessage> args)
    {
        if (_sessions.TryGetValue(args.Session.ConnectionId, out var state))
        {
            state.TryEnqueue(args.Message);
        }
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
                byte selectStatus = state.TryMarkSelected() ? (byte)0 : (byte)1;
                await session.SendAsync(HsmsMessage.CreateSelectResponse(header.SystemBytes, selectStatus, header.SessionId), ct).ConfigureAwait(false);
                break;

            case HsmsSType.DeselectReq:
                byte deselectStatus = state.IsSelected ? (byte)0 : (byte)1;
                state.MarkDeselected(restartT7: true);
                await session.SendAsync(HsmsMessage.CreateDeselectResponse(header.SystemBytes, deselectStatus, header.SessionId), ct).ConfigureAwait(false);
                break;

            case HsmsSType.LinktestReq:
                if (_options.AutoReplyLinktest)
                {
                    await session.SendAsync(HsmsMessage.CreateLinktestResponse(header.SystemBytes, header.SessionId), ct).ConfigureAwait(false);
                }
                break;

            case HsmsSType.SeparateReq:
                state.MarkDeselected(restartT7: false);
                session.Disconnect("HSMS Separate.req received");
                break;

            case HsmsSType.DataMessage:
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
                        if (_logger is not null)
                        {
                            LogServerSubscriberException(_logger, ex, message);
                        }
                    }
                }
                break;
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "Unhandled exception in HsmsServer PrimaryMessageReceived subscriber for {Message}.")]
    private static partial void LogServerSubscriberException(ILogger logger, Exception ex, HsmsMessage message);
}
