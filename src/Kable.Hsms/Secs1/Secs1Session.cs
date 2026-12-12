namespace Kable.Hsms.Secs1;

using System;
using System.Threading;
using System.Threading.Tasks;
using Kable.Core;
using Kable.Exceptions;
using Kable.Hsms.Protocol;
using Kable.Hsms.Secs2;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

/// <summary>
/// Asynchronous SEMI E4 SECS-I session operating over a Kable <see cref="IConnectionContext"/>.
/// Bridges SECS-I block transfers to <see cref="HsmsMessage"/> and <see cref="SecsItem"/> for <c>Kable.Gem</c>.
/// </summary>
public sealed class Secs1Session : IAsyncDisposable
{
    private readonly IConnectionContext _connection;
    private readonly Secs1Options _options;
    private readonly ILogger<Secs1Session>? _logger;
    private readonly Secs1ReassemblyBuffer _reassembly;
    private readonly Secs1ProtocolEngine _engine;
    private readonly Secs1ReplyTracker _replyTracker;
    private readonly object _lifecycleSync = new();

    private CancellationTokenSource? _loopCts;
    private Task? _loopTask;
    private int _nextSystemBytes;
    private int _disposed;

    public ushort DeviceId => _options.DeviceId;
    public bool IsMaster => _options.IsMaster;
    public bool IsRunning => _loopTask is { IsCompleted: false } && Volatile.Read(ref _disposed) == 0;

    public event EventHandler<HsmsMessage>? PrimaryMessageReceived;
    public event EventHandler<Secs1ProtocolErrorEventArgs>? ProtocolError;
    public Action<Secs1ProtocolErrorEventArgs>? OnProtocolError { get; set; }

    public Secs1Session(
        IConnectionContext connection,
        IOptions<Secs1Options> options,
        ILogger<Secs1Session>? logger = null)
        : this(connection, (options ?? throw new ArgumentNullException(nameof(options))).Value, logger)
    {
    }

    public Secs1Session(
        IConnectionContext connection,
        Secs1Options options,
        ILogger<Secs1Session>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        _connection = connection;
        _options = options;
        TimeProvider timeProvider = options.TimeProvider ?? TimeProvider.System;
        _logger = logger;
        _reassembly = new Secs1ReassemblyBuffer(
            options.T4InterBlockTimeout,
            options.MaxMessageSize,
            timeProvider,
            NotifyProtocolError);
        _replyTracker = new Secs1ReplyTracker(options.T3ReplyTimeout, timeProvider, NotifyProtocolError);
        _engine = new Secs1ProtocolEngine(
            connection,
            options,
            timeProvider,
            _reassembly,
            HandleCompletedMessage,
            NotifyProtocolError,
            logger);
    }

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
            _loopTask = Task.Run(() => RunEngineLoopAsync(token), token);
        }

        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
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

        _replyTracker.FailAll("SECS-I session stopped.");
    }

    public async Task<HsmsMessage?> SendPrimaryAsync(
        byte stream,
        byte function,
        SecsItem? body = null,
        bool replyExpected = true,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if ((function & 1) == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(function), "Primary SECS-II message function must be odd and non-zero.");
        }

        RequireRunning();

        uint systemBytes = NextSystemBytes();
        var message = HsmsMessage.CreateData(_options.DeviceId, stream, function, replyExpected, systemBytes, body);
        Secs1Block[] blocks = Secs1BlockCodec.SegmentMessage(message, rBit: !_options.IsMaster);

        if (!replyExpected)
        {
            await EnqueueAndWaitTransferAsync(blocks, ct).ConfigureAwait(false);
            return null;
        }

        var replyTcs = _replyTracker.Register(systemBytes);
        try
        {
            await EnqueueAndWaitTransferAsync(blocks, ct).ConfigureAwait(false);
            return await _replyTracker.AwaitReplyAsync(systemBytes, replyTcs, stream, function, ct).ConfigureAwait(false);
        }
        catch
        {
            _replyTracker.Remove(systemBytes, replyTcs);
            throw;
        }
    }

    public async Task ReplyAsync(HsmsMessage primary, SecsItem? body = null, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(primary);
        if (primary.Header.SType != HsmsSType.DataMessage || (primary.Header.Function & 1) == 0)
        {
            throw new ArgumentException("Can only reply to a primary SECS-II DataMessage.", nameof(primary));
        }

        RequireRunning();

        byte replyFunction = unchecked((byte)(primary.Header.Function + 1));
        var reply = HsmsMessage.CreateData(
            primary.Header.SessionId,
            primary.Header.Stream,
            replyFunction,
            replyExpected: false,
            primary.Header.SystemBytes,
            body);
        Secs1Block[] blocks = Secs1BlockCodec.SegmentMessage(reply, rBit: !_options.IsMaster);
        await EnqueueAndWaitTransferAsync(blocks, ct).ConfigureAwait(false);
    }

    public async Task SendS9ErrorAsync(byte s9Function, HsmsHeader offendingHeader, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if ((s9Function & 1) == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(s9Function), "SECS-II S9Fx function must be odd and non-zero.");
        }

        RequireRunning();

        var s9 = HsmsMessage.CreateS9Error(_options.DeviceId, s9Function, offendingHeader, NextSystemBytes());
        Secs1Block[] blocks = Secs1BlockCodec.SegmentMessage(s9, rBit: !_options.IsMaster);
        await EnqueueAndWaitTransferAsync(blocks, ct).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await StopAsync(CancellationToken.None).ConfigureAwait(false);
        _reassembly.Dispose();
    }

    private async Task RunEngineLoopAsync(CancellationToken ct)
    {
        try
        {
            await _engine.RunAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _replyTracker.FailAll("SECS-I session disconnected.");
        }
    }

    private async Task EnqueueAndWaitTransferAsync(Secs1Block[] blocks, CancellationToken ct)
    {
        var sendTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var work = new OutboundTransferWork(blocks, sendTcs, ct);
        if (!_engine.TryEnqueueOutbound(work))
        {
            throw new DeviceDisconnectedException("SECS-I session is not running.");
        }

        await sendTcs.Task.ConfigureAwait(false);
    }

    private void HandleCompletedMessage(HsmsMessage message)
    {
        if ((message.Header.Function & 1) == 1 && message.Header.Function != 0)
        {
            try
            {
                PrimaryMessageReceived?.Invoke(this, message);
            }
            catch (Exception ex)
            {
                if (_logger is not null)
                {
                    Secs1Log.SubscriberException(_logger, ex, message);
                }
            }

            return;
        }

        if (!_replyTracker.TryComplete(message) && _logger is not null)
        {
            Secs1Log.UnmatchedSecondary(_logger, message);
        }
    }

    private void NotifyProtocolError(Secs1ProtocolErrorKind kind, string message, Secs1BlockHeader? offendingHeader)
    {
        var args = new Secs1ProtocolErrorEventArgs(kind, message, offendingHeader);
        OnProtocolError?.Invoke(args);
        ProtocolError?.Invoke(this, args);
    }

    private void RequireRunning()
    {
        if (!IsRunning)
        {
            throw new DeviceDisconnectedException("SECS-I session is not running. Call StartAsync() first.");
        }
    }

    private uint NextSystemBytes() => unchecked((uint)Interlocked.Increment(ref _nextSystemBytes));
}
