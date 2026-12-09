namespace Kable.Hsms;

using System;
using System.Threading;
using System.Threading.Tasks;
using Kable.Engine;
using Kable.Exceptions;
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
    private readonly Func<IDeviceSession<HsmsMessage>>? _sessionFactory;
    private readonly HsmsOptions _options;
    private readonly ILogger<HsmsClient>? _logger;
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly object _disposeSync = new();

    private IDeviceSession<HsmsMessage>? _session;
    private Task? _disposeTask;
    private CancellationTokenSource? _streamCts;
    private Task? _streamTask;
    private int _nextSystemBytes;
    private volatile bool _isSelected;
    private int _disposed;

    public bool IsConnected => _session?.IsConnected ?? false;
    public bool IsSelected => _isSelected && IsConnected;
    public ushort SessionId => _options.SessionId;

    public event EventHandler<HsmsMessage>? PrimaryMessageReceived;

    public HsmsClient(IDeviceSession<HsmsMessage> session, IOptions<HsmsOptions> options, ILogger<HsmsClient>? logger = null)
        : this(session, (options ?? throw new ArgumentNullException(nameof(options))).Value, logger) { }

    public HsmsClient(IDeviceSession<HsmsMessage> session, HsmsOptions options, ILogger<HsmsClient>? logger = null)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _logger = logger;
    }

    public HsmsClient(Func<IDeviceSession<HsmsMessage>> sessionFactory, IOptions<HsmsOptions> options, ILogger<HsmsClient>? logger = null)
        : this(sessionFactory, (options ?? throw new ArgumentNullException(nameof(options))).Value, logger) { }

    public HsmsClient(Func<IDeviceSession<HsmsMessage>> sessionFactory, HsmsOptions options, ILogger<HsmsClient>? logger = null)
    {
        _sessionFactory = sessionFactory ?? throw new ArgumentNullException(nameof(sessionFactory));
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _logger = logger;
    }

    public HsmsClient(HsmsOptions options, ILogger<HsmsClient>? logger = null)
        : this(() => HsmsServiceCollectionExtensions.CreateDefaultSession(options), options, logger) { }

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            _session ??= _sessionFactory?.Invoke()
                ?? throw new InvalidOperationException("No HSMS session is available.");

            if (!_session.IsConnected)
            {
                await _session.StartAsync(ct).ConfigureAwait(false);
            }

            StartStreamConsumer(_session);

            if (_options.AutoSelect && !_isSelected)
            {
                await SelectCoreAsync(_session, ct).ConfigureAwait(false);
            }
        }
        catch
        {
            await StopStreamConsumerAsync().ConfigureAwait(false);
            if (_session != null && _sessionFactory != null)
            {
                await _session.StopAsync().ConfigureAwait(false);
                await _session.DisposeAsync().ConfigureAwait(false);
                _session = null;
            }
            throw;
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

            await DisconnectCoreAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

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

    public async Task LinktestAsync(CancellationToken ct = default)
    {
        var session = RequireSession();
        var request = HsmsMessage.CreateLinktestRequest(NextSystemBytes());
        var reply = await session.RequestAsync<HsmsMessage>(request, _options.T6ControlTimeout, ct).ConfigureAwait(false);

        if (reply.Header.SType == HsmsSType.RejectReq)
        {
            throw new HsmsException(
                $"HSMS Linktest rejected (reason={reply.Header.RejectReason}).",
                HsmsSType.RejectReq,
                rejectReason: reply.Header.RejectReason);
        }

        if (reply.Header.SType != HsmsSType.LinktestRsp)
        {
            throw new HsmsException($"Unexpected HSMS SType {reply.Header.SType} in response to Linktest.req.", reply.Header.SType);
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
                await DisconnectCoreAsync(CancellationToken.None).ConfigureAwait(false);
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
}
