namespace Kable.Hsms;

using System;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using Kable.Engine;
using Kable.Engine.Lifecycle;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

/// <summary>
/// KableSession-backed asynchronous SEMI E37 HSMS-SS and SEMI E5 SECS-II client.
/// </summary>
public sealed partial class HsmsClient : IHsmsClient
{
    private readonly ManagedSessionLifecycle<HsmsMessage> _lifecycle;
    private readonly HsmsOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<HsmsClient>? _logger;

    [SuppressMessage("IDisposableAnalyzers.Correctness", "IDISP002:Dispose member", Justification = "Disposed in OnDisconnectingAsync via IAsyncDisposable.")]
    [SuppressMessage("IDisposableAnalyzers.Correctness", "IDISP006:Implement IDisposable", Justification = "HsmsClient implements IAsyncDisposable and disposes CTS fields asynchronously.")]
    private CancellationTokenSource? _streamCts;
    private Task? _streamTask;
    [SuppressMessage("IDisposableAnalyzers.Correctness", "IDISP002:Dispose member", Justification = "Disposed in OnDisconnectingAsync via IAsyncDisposable.")]
    [SuppressMessage("IDisposableAnalyzers.Correctness", "IDISP006:Implement IDisposable", Justification = "HsmsClient implements IAsyncDisposable and disposes CTS fields asynchronously.")]
    private CancellationTokenSource? _t7Cts;
    private Task? _t7Task;
    [SuppressMessage("IDisposableAnalyzers.Correctness", "IDISP002:Dispose member", Justification = "Disposed in OnDisconnectingAsync via IAsyncDisposable.")]
    [SuppressMessage("IDisposableAnalyzers.Correctness", "IDISP006:Implement IDisposable", Justification = "HsmsClient implements IAsyncDisposable and disposes CTS fields asynchronously.")]
    private CancellationTokenSource? _linktestCts;
    private Task? _linktestTask;
    private long _lastDisconnectedTimestamp;
    private int _hasDisconnectedOnce;
    private int _backgroundDisconnectScheduled;
    private int _nextSystemBytes;
    private volatile bool _isSelected;

    public bool IsConnected => _lifecycle.IsConnected;
    public bool IsSelected => _isSelected && IsConnected;
    public ushort SessionId => _options.SessionId;

    public event EventHandler<HsmsMessage>? PrimaryMessageReceived;
    public event EventHandler<HsmsProtocolErrorEventArgs>? ProtocolError;
    public Action<HsmsProtocolErrorEventArgs>? OnProtocolError { get; set; }

    public HsmsClient(IDeviceSession<HsmsMessage> session, IOptions<HsmsOptions> options, ILogger<HsmsClient>? logger = null)
        : this(session, (options ?? throw new ArgumentNullException(nameof(options))).Value, logger) { }

    public HsmsClient(IDeviceSession<HsmsMessage> session, HsmsOptions options, ILogger<HsmsClient>? logger = null)
    {
        _lifecycle = new ManagedSessionLifecycle<HsmsMessage>(session);
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _timeProvider = options.TimeProvider ?? TimeProvider.System;
        _logger = logger;
    }

    public HsmsClient(Func<IDeviceSession<HsmsMessage>> sessionFactory, IOptions<HsmsOptions> options, ILogger<HsmsClient>? logger = null)
        : this(sessionFactory, (options ?? throw new ArgumentNullException(nameof(options))).Value, logger) { }

    public HsmsClient(Func<IDeviceSession<HsmsMessage>> sessionFactory, HsmsOptions options, ILogger<HsmsClient>? logger = null)
    {
        _lifecycle = new ManagedSessionLifecycle<HsmsMessage>(sessionFactory);
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _timeProvider = options.TimeProvider ?? TimeProvider.System;
        _logger = logger;
    }

    public HsmsClient(HsmsOptions options, ILogger<HsmsClient>? logger = null)
        : this(() => HsmsServiceCollectionExtensions.CreateDefaultSession(options), options, logger) { }

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        if (!IsConnected)
        {
            await WaitForT5ConnectSeparationAsync(ct).ConfigureAwait(false);
        }

        await _lifecycle.ConnectAsync(
            onConnectedAsync: async (session, token) =>
            {
                Interlocked.Exchange(ref _backgroundDisconnectScheduled, 0);
                StartStreamConsumer(session);

                if (_options.AutoSelect && !_isSelected)
                {
                    await SelectCoreAsync(session, token).ConfigureAwait(false);
                }

                if (_isSelected)
                {
                    StartLinktestLoop(session);
                }
                else
                {
                    await StartT7WatchdogAsync(session).ConfigureAwait(false);
                }
            },
            onConnectFailedAsync: async () =>
            {
                _isSelected = false;
                await StopBackgroundLoopsAsync().ConfigureAwait(false);
                RecordDisconnectedTimestamp();
            },
            ct).ConfigureAwait(false);
    }

    public Task DisconnectAsync(CancellationToken ct = default)
        => _lifecycle.DisconnectAsync(OnDisconnectingAsync, ct);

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

        var session = RequireSession();
        if (_options.AutoSelect && !_isSelected)
        {
            throw new HsmsException("HSMS session is not selected. Call ConnectAsync() first.");
        }

        var request = HsmsMessage.CreateData(_options.SessionId, stream, function, replyExpected, NextSystemBytes(), body);
        if (!replyExpected)
        {
            await session.SendAsync(request, ct).ConfigureAwait(false);
            return null;
        }

        var reply = await session.RequestAsync<HsmsMessage>(request, _options.T3ReplyTimeout, ct).ConfigureAwait(false);
        if (reply.Header.SType == HsmsSType.RejectReq)
        {
            throw new HsmsException(
                $"HSMS message S{stream}F{function} rejected (reason={reply.Header.RejectReason}).",
                HsmsSType.RejectReq,
                rejectReason: reply.Header.RejectReason);
        }

        if (reply.Header.SType != HsmsSType.DataMessage)
        {
            throw new HsmsException($"Unexpected HSMS SType {reply.Header.SType} in reply to S{stream}F{function}.", reply.Header.SType);
        }

        return reply;
    }

    public async Task ReplyAsync(HsmsMessage primary, SecsItem? body = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(primary);
        if (primary.Header.SType != HsmsSType.DataMessage || (primary.Header.Function & 1) == 0)
        {
            throw new ArgumentException("Can only reply to a primary SECS-II DataMessage.", nameof(primary));
        }

        var session = RequireSession();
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

    public async Task SendS9ErrorAsync(byte s9Function, HsmsHeader offendingHeader, CancellationToken ct = default)
    {
        if ((s9Function & 1) == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(s9Function), "SECS-II S9Fx function must be odd and non-zero.");
        }

        var session = RequireSession();
        var s9 = HsmsMessage.CreateS9Error(_options.SessionId, s9Function, offendingHeader, NextSystemBytes());
        await session.SendAsync(s9, ct).ConfigureAwait(false);
    }

    public async Task LinktestAsync(CancellationToken ct = default)
    {
        var session = RequireSession();
        await SendLinktestCoreAsync(session, ct).ConfigureAwait(false);
    }

    public ValueTask DisposeAsync()
        => _lifecycle.DisposeAsync(OnDisconnectingAsync);
}
