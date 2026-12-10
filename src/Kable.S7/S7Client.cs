namespace Kable.S7;

using System;
using System.Threading;
using System.Threading.Tasks;
using Kable.Engine;
using Kable.Engine.Lifecycle;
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
    private readonly ManagedSessionLifecycle<S7Frame> _lifecycle;
    private readonly S7Options _options;
    private readonly ILogger<S7Client>? _logger;

    private bool _handshakeComplete;
    private ushort _negotiatedPduSize;
    private ushort _negotiatedMaxAmqCalling;
    private SemaphoreSlim? _amqGate;
    private int _nextPduRef;

    public bool IsConnected => _lifecycle.IsConnected && _handshakeComplete;
    public ushort NegotiatedPduSize => _negotiatedPduSize;
    public ushort NegotiatedMaxAmqCalling => _negotiatedMaxAmqCalling;
    public TimeSpan DefaultTimeout { get; set; }

    public S7Client(IDeviceSession<S7Frame> session, IOptions<S7Options> options, ILogger<S7Client>? logger = null)
        : this(session, (options ?? throw new ArgumentNullException(nameof(options))).Value, logger) { }

    public S7Client(IDeviceSession<S7Frame> session, S7Options options, ILogger<S7Client>? logger = null)
    {
        _lifecycle = new ManagedSessionLifecycle<S7Frame>(session);
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _logger = logger;
        DefaultTimeout = options.Timeout;
    }

    public S7Client(Func<IDeviceSession<S7Frame>> sessionFactory, IOptions<S7Options> options, ILogger<S7Client>? logger = null)
        : this(sessionFactory, (options ?? throw new ArgumentNullException(nameof(options))).Value, logger) { }

    public S7Client(Func<IDeviceSession<S7Frame>> sessionFactory, S7Options options, ILogger<S7Client>? logger = null)
    {
        _lifecycle = new ManagedSessionLifecycle<S7Frame>(sessionFactory);
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _logger = logger;
        DefaultTimeout = options.Timeout;
    }

    public S7Client(S7Options options, ILogger<S7Client>? logger = null)
        : this(() => S7ServiceCollectionExtensions.CreateDefaultSession(options), options, logger) { }

    public Task ConnectAsync(CancellationToken ct = default)
    {
        return _lifecycle.ConnectAsync(
            onConnectedAsync: async (session, token) =>
            {
                if (_handshakeComplete)
                {
                    return;
                }

                ushort localTsap = _options.LocalTsap ?? S7ProtocolConstants.DefaultLocalTsap;
                ushort remoteTsap = _options.RemoteTsap
                    ?? S7PduBuilder.CalculateRemoteTsap(_options.Rack, _options.Slot, _options.ConnectionType);

                var cotpCr = S7PduBuilder.BuildCotpConnectionRequest(localTsap, remoteTsap);
                var cotpCc = await session.RequestAsync<S7Frame>(cotpCr, DefaultTimeout, token).ConfigureAwait(false);
                S7PduParser.ParseCotpConnectionConfirm(cotpCc);

                ushort pduRef = NextPduReference();
                var setupReq = S7PduBuilder.BuildSetupCommRequest(
                    pduRef,
                    _options.PduSize,
                    _options.MaxAmqCalling,
                    _options.MaxAmqCalled);
                var setupReply = await session.RequestAsync<S7Frame>(setupReq, DefaultTimeout, token).ConfigureAwait(false);
                var negotiated = S7PduParser.ParseSetupCommResponse(setupReply, pduRef);

                _negotiatedPduSize = negotiated.PduSize;
                _negotiatedMaxAmqCalling = Math.Max((ushort)1, negotiated.MaxAmqCalling);
                var newGate = new SemaphoreSlim(_negotiatedMaxAmqCalling, _negotiatedMaxAmqCalling);
                Interlocked.Exchange(ref _amqGate, newGate)?.Dispose();
                _handshakeComplete = true;
                if (_logger is not null)
                {
                    LogSessionConnected(_logger, localTsap, remoteTsap, _negotiatedPduSize);
                }
            },
            onConnectFailedAsync: () =>
            {
                ResetSessionState();
                return Task.CompletedTask;
            },
            ct);
    }

    public Task DisconnectAsync(CancellationToken ct = default)
        => _lifecycle.DisconnectAsync(OnDisconnectingAsync, ct);

    public ValueTask DisposeAsync()
        => _lifecycle.DisposeAsync(OnDisconnectingAsync);

    private Task OnDisconnectingAsync(IDeviceSession<S7Frame> session, CancellationToken ct)
    {
        ResetSessionState();
        return Task.CompletedTask;
    }

    private void ResetSessionState()
    {
        _handshakeComplete = false;
        _negotiatedPduSize = 0;
        _negotiatedMaxAmqCalling = 0;
        Interlocked.Exchange(ref _amqGate, null)?.Dispose();
    }

    private async Task<S7Frame> SendS7RequestAsync(
        IDeviceSession<S7Frame> session,
        S7Frame request,
        CancellationToken ct)
    {
        var gate = Volatile.Read(ref _amqGate);
        if (gate is null)
        {
            return await session.RequestAsync<S7Frame>(request, DefaultTimeout, ct).ConfigureAwait(false);
        }

        try
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (ObjectDisposedException ex)
        {
            throw new DeviceDisconnectedException("S7 session disconnected while waiting for AMQ concurrency slot.", ex);
        }

        try
        {
            return await session.RequestAsync<S7Frame>(request, DefaultTimeout, ct).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                gate.Release();
            }
            catch (ObjectDisposedException)
            {
                // Ignore if DisconnectAsync or DisposeAsync disposed the gate while this request was in flight.
            }
        }
    }

    private IDeviceSession<S7Frame> RequireConnectedSession()
    {
        var session = _lifecycle.RequireSession("S7 session is not connected. Call ConnectAsync() first.");
        if (!session.IsConnected || !_handshakeComplete)
        {
            throw new DeviceDisconnectedException("S7 session is not connected. Call ConnectAsync() first.");
        }

        return session;
    }

    private ushort NextPduReference() => unchecked((ushort)Interlocked.Increment(ref _nextPduRef));

    [LoggerMessage(Level = LogLevel.Debug, Message = "S7 session connected (LocalTSAP=0x{LocalTsap:X4}, RemoteTSAP=0x{RemoteTsap:X4}, PduSize={PduSize}).")]
    private static partial void LogSessionConnected(ILogger logger, ushort localTsap, ushort remoteTsap, ushort pduSize);
}
