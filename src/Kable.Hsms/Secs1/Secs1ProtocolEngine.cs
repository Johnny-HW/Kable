namespace Kable.Hsms.Secs1;

using System;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Kable.Core;
using Kable.Exceptions;
using Kable.Hsms.Protocol;
using Microsoft.Extensions.Logging;

internal sealed record OutboundTransferWork(
    Secs1Block[] Blocks,
    TaskCompletionSource<bool> SendCompleted,
    CancellationToken CancellationToken);

internal sealed class Secs1ProtocolEngine
{
    private readonly Secs1Options _options;
    private readonly Secs1WireReader _wireReader;
    private readonly Secs1BlockTransceiver _transceiver;
    private readonly Channel<OutboundTransferWork> _outboundChannel = Channel.CreateUnbounded<OutboundTransferWork>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
    private readonly ILogger? _logger;

    public Secs1ProtocolEngine(
        IConnectionContext connection,
        Secs1Options options,
        TimeProvider timeProvider,
        Secs1ReassemblyBuffer reassembly,
        Action<HsmsMessage> onMessageReceived,
        Action<Secs1ProtocolErrorKind, string, Secs1BlockHeader?> onProtocolError,
        ILogger? logger)
    {
        _options = options;
        _wireReader = new Secs1WireReader(connection.Input, timeProvider);
        _transceiver = new Secs1BlockTransceiver(
            connection,
            options,
            timeProvider,
            _wireReader,
            reassembly,
            onMessageReceived,
            onProtocolError);
        _logger = logger;
    }

    public bool TryEnqueueOutbound(OutboundTransferWork work) => _outboundChannel.Writer.TryWrite(work);

    public async Task RunAsync(CancellationToken ct)
    {
        Task pumpTask = _wireReader.PumpInputAsync(ct);
        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (_wireReader.HasBufferedData)
                {
                    if (!await HandleIdleInboundByteAsync(ct).ConfigureAwait(false))
                    {
                        break;
                    }

                    continue;
                }

                if (_outboundChannel.Reader.TryRead(out var work))
                {
                    await ExecuteOutboundTransferAsync(work, ct).ConfigureAwait(false);
                    continue;
                }

                if (!await WaitForActivityAsync(ct).ConfigureAwait(false))
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Normal shutdown
        }
        catch (Exception ex) when (ex is DeviceDisconnectedException or InvalidOperationException or ObjectDisposedException)
        {
            if (_logger is not null)
            {
                Secs1Log.ProtocolLoopStopped(_logger, ex);
            }
        }
        catch (Exception ex)
        {
            if (_logger is not null)
            {
                Secs1Log.ProtocolLoopFaulted(_logger, ex);
            }
        }
        finally
        {
            _outboundChannel.Writer.TryComplete();
            FailAllQueuedOutbound("SECS-I session disconnected.");
            try
            {
                await pumpTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Expected during teardown
            }
        }
    }

    private async ValueTask<bool> WaitForActivityAsync(CancellationToken ct)
    {
        using var wakeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task<bool> rxWait = _wireReader.WaitToReadAsync(wakeCts.Token).AsTask();
        Task<bool> txWait = _outboundChannel.Reader.WaitToReadAsync(wakeCts.Token).AsTask();

        Task<bool> finished = await Task.WhenAny(rxWait, txWait).ConfigureAwait(false);
        await wakeCts.CancelAsync().ConfigureAwait(false);

        bool rxReady = await AwaitWaitTaskSafeAsync(rxWait).ConfigureAwait(false);
        bool txReady = await AwaitWaitTaskSafeAsync(txWait).ConfigureAwait(false);

        if (ReferenceEquals(finished, rxWait) && !rxReady && !_wireReader.HasBufferedData)
        {
            return false;
        }

        return rxReady || txReady || _wireReader.HasBufferedData;
    }

    private static async ValueTask<bool> AwaitWaitTaskSafeAsync(Task<bool> waitTask)
    {
        try
        {
            return await waitTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private async ValueTask<bool> HandleIdleInboundByteAsync(CancellationToken ct)
    {
        var (status, value) = await _wireReader.ReadByteAsync(_options.T2ProtocolTimeout, ct).ConfigureAwait(false);
        if (status == Secs1ReadStatus.Eof)
        {
            return false;
        }

        if (status == Secs1ReadStatus.Ok && value == Secs1BlockCodec.Enq)
        {
            await _transceiver.SendControlByteAsync(Secs1BlockCodec.Eot, ct).ConfigureAwait(false);
            return await _transceiver.ReceiveBlockAsync(ct).ConfigureAwait(false);
        }

        return true;
    }

    private async ValueTask ExecuteOutboundTransferAsync(OutboundTransferWork work, CancellationToken ct)
    {
        if (work.CancellationToken.IsCancellationRequested)
        {
            work.SendCompleted.TrySetCanceled(work.CancellationToken);
            return;
        }

        try
        {
            for (int i = 0; i < work.Blocks.Length; i++)
            {
                await _transceiver.SendBlockWithRetryAsync(work.Blocks[i], work.CancellationToken, ct).ConfigureAwait(false);
            }

            work.SendCompleted.TrySetResult(true);
        }
        catch (OperationCanceledException) when (work.CancellationToken.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            work.SendCompleted.TrySetCanceled(work.CancellationToken);
        }
        catch (Exception ex) when (ex is Secs1Exception or DeviceDisconnectedException)
        {
            work.SendCompleted.TrySetException(ex);
        }
        catch (OperationCanceledException)
        {
            work.SendCompleted.TrySetException(new DeviceDisconnectedException("SECS-I session stopped during transfer."));
        }
    }

    private void FailAllQueuedOutbound(string reason)
    {
        while (_outboundChannel.Reader.TryRead(out var work))
        {
            work.SendCompleted.TrySetException(new DeviceDisconnectedException(reason));
        }
    }
}
