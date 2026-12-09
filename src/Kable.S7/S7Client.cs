namespace Kable.S7;

using System;
using System.Threading;
using System.Threading.Tasks;
using Kable.Engine;
using Kable.Exceptions;
using Kable.S7.Protocol;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

/// <summary>
/// KableSession-backed asynchronous Siemens S7comm client (RFC1006 ISO-on-TCP, TCP 102).
/// </summary>
public sealed partial class S7Client : IS7Client
{
    private readonly Func<IDeviceSession<S7Frame>>? _sessionFactory;
    private readonly S7Options _options;
    private readonly ILogger<S7Client>? _logger;
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly object _disposeSync = new();

    private IDeviceSession<S7Frame>? _session;
    private Task? _disposeTask;
    private bool _handshakeComplete;
    private ushort _negotiatedPduSize;
    private int _nextPduRef;
    private int _disposed;

    public bool IsConnected => (_session?.IsConnected ?? false) && _handshakeComplete;
    public ushort NegotiatedPduSize => _negotiatedPduSize;
    public TimeSpan DefaultTimeout { get; set; }

    public S7Client(IDeviceSession<S7Frame> session, IOptions<S7Options> options, ILogger<S7Client>? logger = null)
        : this(session, (options ?? throw new ArgumentNullException(nameof(options))).Value, logger) { }

    public S7Client(IDeviceSession<S7Frame> session, S7Options options, ILogger<S7Client>? logger = null)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _logger = logger;
        DefaultTimeout = options.Timeout;
    }

    public S7Client(Func<IDeviceSession<S7Frame>> sessionFactory, IOptions<S7Options> options, ILogger<S7Client>? logger = null)
        : this(sessionFactory, (options ?? throw new ArgumentNullException(nameof(options))).Value, logger) { }

    public S7Client(Func<IDeviceSession<S7Frame>> sessionFactory, S7Options options, ILogger<S7Client>? logger = null)
    {
        _sessionFactory = sessionFactory ?? throw new ArgumentNullException(nameof(sessionFactory));
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _logger = logger;
        DefaultTimeout = options.Timeout;
    }

    public S7Client(S7Options options, ILogger<S7Client>? logger = null)
        : this(() => S7ServiceCollectionExtensions.CreateDefaultSession(options), options, logger) { }

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            _session ??= _sessionFactory?.Invoke()
                ?? throw new InvalidOperationException("No S7 session is available.");

            if (!_session.IsConnected)
            {
                _handshakeComplete = false;
                _negotiatedPduSize = 0;
                await _session.StartAsync(ct).ConfigureAwait(false);
            }

            if (!_handshakeComplete)
            {
                ushort localTsap = _options.LocalTsap ?? S7ProtocolConstants.DefaultLocalTsap;
                ushort remoteTsap = _options.RemoteTsap
                    ?? S7PduBuilder.CalculateRemoteTsap(_options.Rack, _options.Slot, _options.ConnectionType);

                var cotpCr = S7PduBuilder.BuildCotpConnectionRequest(localTsap, remoteTsap);
                var cotpCc = await _session.RequestAsync<S7Frame>(cotpCr, DefaultTimeout, ct).ConfigureAwait(false);
                S7PduParser.ParseCotpConnectionConfirm(cotpCc);

                ushort pduRef = NextPduReference();
                var setupReq = S7PduBuilder.BuildSetupCommRequest(
                    pduRef,
                    _options.PduSize,
                    _options.MaxAmqCalling,
                    _options.MaxAmqCalled);
                var setupReply = await _session.RequestAsync<S7Frame>(setupReq, DefaultTimeout, ct).ConfigureAwait(false);
                var negotiated = S7PduParser.ParseSetupCommResponse(setupReply, pduRef);

                _negotiatedPduSize = negotiated.PduSize;
                _handshakeComplete = true;
                if (_logger is not null)
                {
                    LogSessionConnected(_logger, localTsap, remoteTsap, _negotiatedPduSize);
                }
            }
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public async Task DisconnectAsync(CancellationToken ct = default)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            await DisconnectCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public ValueTask DisposeAsync()
    {
        Task disposeTask;
        lock (_disposeSync)
        {
            Interlocked.Exchange(ref _disposed, 1);
            disposeTask = _disposeTask ??= DisposeCoreAsync();
        }

        return new ValueTask(disposeTask);
    }

    private async Task DisposeCoreAsync()
    {
        await _lifecycleGate.WaitAsync().ConfigureAwait(false);
        try
        {
            try
            {
                await DisconnectCoreAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is DeviceDisconnectedException or OperationCanceledException)
            {
                if (_logger is not null)
                {
                    LogDisposalDisconnectIgnored(_logger, ex);
                }
            }
            finally
            {
                if (_session != null)
                {
                    await _session.DisposeAsync().ConfigureAwait(false);
                    _session = null;
                }
            }
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    private async Task DisconnectCoreAsync()
    {
        _handshakeComplete = false;
        _negotiatedPduSize = 0;

        var session = _session;
        if (session == null)
        {
            return;
        }

        await session.StopAsync().ConfigureAwait(false);
        if (_sessionFactory != null)
        {
            await session.DisposeAsync().ConfigureAwait(false);
            _session = null;
        }
    }

    private IDeviceSession<S7Frame> RequireConnectedSession()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (_session == null || !_session.IsConnected || !_handshakeComplete)
        {
            throw new DeviceDisconnectedException("S7 session is not connected. Call ConnectAsync() first.");
        }

        return _session;
    }

    private ushort NextPduReference() => unchecked((ushort)Interlocked.Increment(ref _nextPduRef));

    [LoggerMessage(Level = LogLevel.Debug, Message = "S7 session connected (LocalTSAP=0x{LocalTsap:X4}, RemoteTSAP=0x{RemoteTsap:X4}, PduSize={PduSize}).")]
    private static partial void LogSessionConnected(ILogger logger, ushort localTsap, ushort remoteTsap, ushort pduSize);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Ignoring disconnect failure during S7Client disposal.")]
    private static partial void LogDisposalDisconnectIgnored(ILogger logger, Exception ex);
}
