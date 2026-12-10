namespace Kable.Gem.Routing;

using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Kable.Exceptions;
using Kable.Gem.Abstractions;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;
using Microsoft.Extensions.Logging;

/// <summary>
/// Routes primary SECS-II <see cref="HsmsMessage"/> instances by (Stream, Function) and emits SEMI E5 S9Fx errors automatically.
/// </summary>
public sealed partial class GemStreamRouter
{
    private readonly ConcurrentDictionary<(byte Stream, byte Function), Func<HsmsMessage, CancellationToken, Task<SecsItem?>>> _handlers = new();
    private readonly ConcurrentDictionary<byte, int> _streamCounts = new();
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<GemStreamRouter>? _logger;

    public bool ValidateDeviceId { get; set; }
    public ushort? ExpectedDeviceId { get; set; }
    public TimeSpan TransactionTimeout { get; set; }

    public GemStreamRouter(
        bool validateDeviceId = false,
        TimeSpan? transactionTimeout = null,
        TimeProvider? timeProvider = null,
        ILogger<GemStreamRouter>? logger = null)
    {
        ValidateDeviceId = validateDeviceId;
        TransactionTimeout = transactionTimeout ?? TimeSpan.Zero;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger;
    }

    public GemStreamRouter(
        ushort expectedDeviceId,
        TimeSpan? transactionTimeout = null,
        TimeProvider? timeProvider = null,
        ILogger<GemStreamRouter>? logger = null)
        : this(validateDeviceId: true, transactionTimeout, timeProvider, logger)
    {
        ExpectedDeviceId = expectedDeviceId;
    }

    public void Register(byte stream, byte function, Func<HsmsMessage, CancellationToken, Task<SecsItem?>> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        var key = (stream, function);
        bool added = false;
        _handlers.AddOrUpdate(
            key,
            _ =>
            {
                added = true;
                return handler;
            },
            (_, _) => handler);

        if (added)
        {
            _streamCounts.AddOrUpdate(stream, 1, static (_, count) => count + 1);
        }
    }

    public void Register(byte stream, byte function, Func<HsmsMessage, SecsItem?> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        Register(stream, function, (msg, _) => Task.FromResult(handler(msg)));
    }

    public bool Unregister(byte stream, byte function)
    {
        if (!_handlers.TryRemove((stream, function), out _))
        {
            return false;
        }

        _streamCounts.AddOrUpdate(stream, 0, static (_, count) => count > 0 ? count - 1 : 0);
        return true;
    }

    public IDisposable Attach(IGemTransport transport, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(transport);
        return new TransportAttachment(this, transport, ct);
    }

    public async Task DispatchAsync(IGemTransport transport, HsmsMessage message, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(message);

        var header = message.Header;
        if (header.SType != HsmsSType.DataMessage || (header.Function & 1) == 0)
        {
            return;
        }

        if (header.Stream == 9)
        {
            if (_handlers.TryGetValue((header.Stream, header.Function), out var s9Handler))
            {
                _ = await s9Handler(message, ct).ConfigureAwait(false);
            }

            return;
        }

        if (ValidateDeviceId)
        {
            ushort expectedId = ExpectedDeviceId ?? transport.DeviceId;
            if (header.SessionId != expectedId)
            {
                await transport.SendS9ErrorAsync(message, 1, ct).ConfigureAwait(false);
                return;
            }
        }

        if (!_handlers.TryGetValue((header.Stream, header.Function), out var handler))
        {
            byte s9Function = IsStreamRegistered(header.Stream) ? (byte)5 : (byte)3;
            await transport.SendS9ErrorAsync(message, s9Function, ct).ConfigureAwait(false);
            return;
        }

        await ExecuteHandlerAsync(transport, message, handler, ct).ConfigureAwait(false);
    }

    private bool IsStreamRegistered(byte stream)
        => _streamCounts.TryGetValue(stream, out int count) && count > 0;

    private async Task ExecuteHandlerAsync(
        IGemTransport transport,
        HsmsMessage message,
        Func<HsmsMessage, CancellationToken, Task<SecsItem?>> handler,
        CancellationToken ct)
    {
        try
        {
            if (message.HasBody)
            {
                _ = message.DecodeBody();
            }

            SecsItem? reply = TransactionTimeout > TimeSpan.Zero
                ? await InvokeWithTimeoutAsync(message, handler, ct).ConfigureAwait(false)
                : await handler(message, ct).ConfigureAwait(false);

            if (message.Header.WBit)
            {
                await transport.ReplyAsync(message, reply, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is FormatException or ProtocolViolationException)
        {
            await transport.SendS9ErrorAsync(message, 7, ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            await transport.SendS9ErrorAsync(message, 9, ct).ConfigureAwait(false);
        }
    }

    private async Task<SecsItem?> InvokeWithTimeoutAsync(
        HsmsMessage message,
        Func<HsmsMessage, CancellationToken, Task<SecsItem?>> handler,
        CancellationToken ct)
    {
        using var timeoutCts = new CancellationTokenSource();
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
        var timer = _timeProvider.CreateTimer(
            static state => _ = ((CancellationTokenSource)state!).CancelAsync(),
            timeoutCts,
            TransactionTimeout,
            Timeout.InfiniteTimeSpan);

        try
        {
            return await handler(message, linkedCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw new TimeoutException($"GEM handler timed out after {TransactionTimeout.TotalMilliseconds:F0} ms.", ex);
        }
        finally
        {
            await timer.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task DispatchFromEventAsync(IGemTransport transport, HsmsMessage message, CancellationToken ct)
    {
        try
        {
            await DispatchAsync(transport, message, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Normal shutdown
        }
        catch (Exception ex) when (ex is DeviceDisconnectedException or ObjectDisposedException or InvalidOperationException)
        {
            if (_logger is not null)
            {
                LogDispatchTransportClosed(_logger, ex, message);
            }
        }
        catch (Exception ex)
        {
            if (_logger is not null)
            {
                LogDispatchFailed(_logger, ex, message);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "GEM dispatch aborted because transport closed for {Message}.")]
    private static partial void LogDispatchTransportClosed(ILogger logger, Exception ex, HsmsMessage message);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Unhandled exception while routing GEM message {Message}.")]
    private static partial void LogDispatchFailed(ILogger logger, Exception ex, HsmsMessage message);

    private sealed class TransportAttachment : IDisposable
    {
        private readonly GemStreamRouter _router;
        private readonly IGemTransport _transport;
        private readonly CancellationToken _ct;
        private int _disposed;

        public TransportAttachment(GemStreamRouter router, IGemTransport transport, CancellationToken ct)
        {
            _router = router;
            _transport = transport;
            _ct = ct;
            _transport.PrimaryMessageReceived += OnPrimaryMessageReceived;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                _transport.PrimaryMessageReceived -= OnPrimaryMessageReceived;
            }
        }

        private void OnPrimaryMessageReceived(object? sender, HsmsMessage message)
            => _ = _router.DispatchFromEventAsync(_transport, message, _ct);
    }
}
