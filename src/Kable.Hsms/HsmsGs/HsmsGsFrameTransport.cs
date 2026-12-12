namespace Kable.Hsms.HsmsGs;

using System;
using System.Buffers;
using System.Globalization;
using System.IO.Pipelines;
using System.Threading;
using System.Threading.Tasks;
using Kable.Core;
using Kable.Exceptions;
using Kable.Hsms.Codecs;
using Kable.Hsms.Protocol;
using Microsoft.Extensions.Logging;

internal sealed class HsmsGsFrameTransport : IDisposable
{
    private readonly IConnectionContext _connection;
    private readonly HsmsGsOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly HsmsCodec _codec;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly ArrayBufferWriter<byte> _txWriter = new(256);
    private readonly ILogger? _logger;

    public HsmsGsFrameTransport(
        IConnectionContext connection,
        HsmsGsOptions options,
        TimeProvider timeProvider,
        ILogger? logger)
    {
        _connection = connection;
        _options = options;
        _timeProvider = timeProvider;
        _codec = new HsmsCodec(options.MaxMessageSize, options.T8NetworkIntercharacterTimeout, timeProvider);
        _logger = logger;
    }

    public async Task SendAsync(HsmsMessage message, CancellationToken ct)
    {
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            _txWriter.Clear();
            _codec.Encode(message, _txWriter);
            _connection.Output.Write(_txWriter.WrittenSpan);
            await _connection.Output.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task RunReceiveLoopAsync(
        Func<HsmsMessage, CancellationToken, ValueTask<bool>> onMessageAsync,
        Action<HsmsProtocolErrorKind, string> onT8Timeout,
        Action onLoopExited,
        CancellationToken ct)
    {
        bool hasPartialFrame = false;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                ReadResult read = await ReadWithOptionalT8Async(hasPartialFrame, ct).ConfigureAwait(false);
                ReadOnlySequence<byte> buffer = read.Buffer;

                while (_codec.TryDecode(ref buffer, out var message))
                {
                    bool keepRunning = await onMessageAsync(message, ct).ConfigureAwait(false);
                    if (!keepRunning)
                    {
                        _connection.Input.AdvanceTo(buffer.Start);
                        return;
                    }
                }

                hasPartialFrame = !buffer.IsEmpty;
                _connection.Input.AdvanceTo(buffer.Start, buffer.End);
                if (read.IsCompleted)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Normal shutdown
        }
        catch (ProtocolViolationException ex)
        {
            onT8Timeout(HsmsProtocolErrorKind.IntercharacterTimeoutT8, ex.Message);
        }
        catch (Exception ex) when (ex is DeviceDisconnectedException or InvalidOperationException or ObjectDisposedException)
        {
            if (_logger is not null)
            {
                HsmsGsLog.ReceiveLoopStopped(_logger, ex);
            }
        }
        catch (Exception ex)
        {
            if (_logger is not null)
            {
                HsmsGsLog.ReceiveLoopFaulted(_logger, ex);
            }
        }
        finally
        {
            onLoopExited();
        }
    }

    public void Dispose() => _writeLock.Dispose();

    private async ValueTask<ReadResult> ReadWithOptionalT8Async(bool hasPartialFrame, CancellationToken ct)
    {
        if (!hasPartialFrame || _options.T8NetworkIntercharacterTimeout <= TimeSpan.Zero)
        {
            return await _connection.Input.ReadAsync(ct).ConfigureAwait(false);
        }

        using var t8Cts = new CancellationTokenSource();
        ITimer timer = _timeProvider.CreateTimer(
            static state => _ = ((CancellationTokenSource)state!).CancelAsync(),
            t8Cts,
            _options.T8NetworkIntercharacterTimeout,
            Timeout.InfiniteTimeSpan);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, t8Cts.Token);

        try
        {
            return await _connection.Input.ReadAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (t8Cts.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw new ProtocolViolationException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"HSMS-GS T8 network intercharacter timeout ({_options.T8NetworkIntercharacterTimeout.TotalMilliseconds:F0} ms) exceeded."),
                ex);
        }
        finally
        {
            await timer.DisposeAsync().ConfigureAwait(false);
        }
    }
}
