namespace Kable.Hsms.HsmsGs;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Kable.Core;
using Kable.Exceptions;
using Kable.Hsms.Protocol;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

/// <summary>
/// SEMI E37.2 HSMS-GS multiplexer managing multiple independent logical <see cref="HsmsGsSessionHandle"/> instances
/// over a single shared <see cref="IConnectionContext"/>.
/// </summary>
public sealed class HsmsGsMultiplexer : IAsyncDisposable
{
    private readonly IConnectionContext _connection;
    private readonly HsmsGsOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<HsmsGsMultiplexer>? _logger;
    private readonly ConcurrentDictionary<ushort, HsmsGsSessionHandle> _sessions = new();
    private readonly HsmsGsPendingTracker _pendingControl = new();
    private readonly HsmsGsWatchdogs _watchdogs;
    private readonly HsmsGsFrameTransport _transport;
    private readonly HsmsGsMessageDispatcher _dispatcher;
    private readonly HsmsGsControlClient _controlClient;
    private readonly object _lifecycleSync = new();

    private CancellationTokenSource? _loopCts;
    private Task? _loopTask;
    private int _nextSystemBytes;
    private int _disposed;

    public HsmsGsRole Role => _options.Role;
    public bool IsRunning => _loopTask is { IsCompleted: false } && Volatile.Read(ref _disposed) == 0;
    public IReadOnlyCollection<HsmsGsSessionHandle> Sessions => (IReadOnlyCollection<HsmsGsSessionHandle>)_sessions.Values;

    public bool HasSelectedSession => _sessions.Values.Any(static s => s.IsSelected);

    public event EventHandler<HsmsGsSessionEventArgs>? SessionSelected;
    public event EventHandler<HsmsGsSessionEventArgs>? SessionDeselected;
    public event EventHandler<string>? Separated;
    public event EventHandler<HsmsProtocolErrorEventArgs>? ProtocolError;
    public Action<HsmsProtocolErrorEventArgs>? OnProtocolError { get; set; }

    public HsmsGsMultiplexer(
        IConnectionContext connection,
        IOptions<HsmsGsOptions> options,
        ILogger<HsmsGsMultiplexer>? logger = null)
        : this(connection, (options ?? throw new ArgumentNullException(nameof(options))).Value, logger)
    {
    }

    public HsmsGsMultiplexer(
        IConnectionContext connection,
        HsmsGsOptions options,
        ILogger<HsmsGsMultiplexer>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        _connection = connection;
        _options = options;
        _timeProvider = options.TimeProvider ?? TimeProvider.System;
        _logger = logger;

        HashSet<ushort>? allowedIds = options.AllowedSessionIds is null ? null : [.. options.AllowedSessionIds];
        _watchdogs = new HsmsGsWatchdogs(options, _timeProvider, () => HasSelectedSession, OnWatchdogTimeout, () => LinktestAsync(CancellationToken.None));
        _transport = new HsmsGsFrameTransport(connection, options, _timeProvider, logger);
        _controlClient = new HsmsGsControlClient(options, _timeProvider, _pendingControl, NextSystemBytes, SendMessageAsync);
        _dispatcher = new HsmsGsMessageDispatcher(
            options, _sessions, allowedIds, _pendingControl, _watchdogs,
            GetOrAddSession, SendMessageAsync, OnHandleSelected, OnHandleDeselected, OnInboundSeparate, NotifyProtocolError);
    }

    public HsmsGsSessionHandle GetOrAddSession(ushort sessionId)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        return _sessions.GetOrAdd(
            sessionId,
            id => new HsmsGsSessionHandle(id, this, _options.T3ReplyTimeout, _timeProvider, _logger));
    }

    public bool TryGetSession(ushort sessionId, out HsmsGsSessionHandle? handle)
        => _sessions.TryGetValue(sessionId, out handle);

    public Task StartAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ct.ThrowIfCancellationRequested();

        lock (_lifecycleSync)
        {
            if (_loopTask is { IsCompleted: false })
            {
                return Task.CompletedTask;
            }

            var cts = CancellationTokenSource.CreateLinkedTokenSource(_connection.ConnectionClosed);
            Interlocked.Exchange(ref _loopCts, cts)?.Dispose();
            var token = cts.Token;
            _loopTask = Task.Run(() => RunLoopAsync(token), token);
        }

        _watchdogs.RefreshSelectionState();
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        _watchdogs.StopAll();

        CancellationTokenSource? cts;
        Task? loopTask;
        lock (_lifecycleSync)
        {
            cts = _loopCts;
            loopTask = _loopTask;
            _loopCts = null;
            _loopTask = null;
        }

        if (cts is not null)
        {
            await cts.CancelAsync().ConfigureAwait(false);
            cts.Dispose();
        }

        if (loopTask is not null)
        {
            try
            {
                await loopTask.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // Expected on StopAsync cancellation
            }
        }

        TerminateAllLogicalSessions("HSMS-GS multiplexer stopped.");
    }

    public Task LinktestAsync(CancellationToken ct = default)
    {
        RequireRunning();
        return _controlClient.LinktestAsync(ct);
    }

    public async Task SeparateAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (IsRunning && !_connection.ConnectionClosed.IsCancellationRequested)
        {
            var separate = HsmsMessage.CreateSeparateRequest(NextSystemBytes(), HsmsHeader.ControlSessionId);
            await SendMessageAsync(separate, ct).ConfigureAwait(false);
        }

        await StopAsync(ct).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await StopAsync(CancellationToken.None).ConfigureAwait(false);
        _watchdogs.Dispose();
        _transport.Dispose();
    }

    internal uint NextSystemBytes() => unchecked((uint)Interlocked.Increment(ref _nextSystemBytes));

    internal async Task SelectSessionAsync(HsmsGsSessionHandle handle, CancellationToken ct)
    {
        RequireRunning();
        if (await _controlClient.SelectSessionAsync(handle, ct).ConfigureAwait(false))
        {
            _watchdogs.RefreshSelectionState();
            OnHandleSelected(handle, "HSMS-GS Select.rsp");
        }
    }

    internal async Task DeselectSessionAsync(HsmsGsSessionHandle handle, CancellationToken ct)
    {
        RequireRunning();
        if (await _controlClient.DeselectSessionAsync(handle, ct).ConfigureAwait(false))
        {
            handle.FailAllPending(
                string.Create(CultureInfo.InvariantCulture, $"HSMS-GS session {handle.SessionId} deselected."));
            _watchdogs.RefreshSelectionState();
            OnHandleDeselected(handle, "HSMS-GS Deselect.rsp");
        }
    }

    internal Task SendMessageAsync(HsmsMessage message, CancellationToken ct)
    {
        RequireRunning();
        return _transport.SendAsync(message, ct);
    }

    private Task RunLoopAsync(CancellationToken ct)
        => _transport.RunReceiveLoopAsync(
            _dispatcher.DispatchAsync,
            (kind, msg) => NotifyProtocolError(kind, msg),
            () =>
            {
                _watchdogs.StopAll();
                TerminateAllLogicalSessions("HSMS-GS connection closed.");
            },
            ct);

    private void OnHandleSelected(HsmsGsSessionHandle handle, string reason)
    {
        handle.NotifySelectedChanged(true);
        SessionSelected?.Invoke(this, new HsmsGsSessionEventArgs(handle, reason));
    }

    private void OnHandleDeselected(HsmsGsSessionHandle handle, string reason)
    {
        handle.NotifySelectedChanged(false);
        SessionDeselected?.Invoke(this, new HsmsGsSessionEventArgs(handle, reason));
    }

    private void OnInboundSeparate(string reason)
    {
        TerminateAllLogicalSessions(reason);
        Separated?.Invoke(this, reason);
    }

    private void TerminateAllLogicalSessions(string reason)
    {
        _pendingControl.FailAll(reason);
        foreach (var kvp in _sessions)
        {
            var handle = kvp.Value;
            bool wasSelected = handle.TryMarkDeselected();
            handle.FailAllPending(reason);
            if (wasSelected)
            {
                OnHandleDeselected(handle, reason);
            }
        }
    }

    private void OnWatchdogTimeout(HsmsProtocolErrorKind kind, string message)
    {
        NotifyProtocolError(kind, message);
        _connection.Abort(message);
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

    private void RequireRunning()
    {
        if (!IsRunning)
        {
            throw new DeviceDisconnectedException("HSMS-GS multiplexer is not running. Call StartAsync() first.");
        }
    }
}
