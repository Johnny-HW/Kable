namespace Kable.Engine;

using System;
using System.Collections.Generic;
using System.IO.Pipelines;
using System.Threading;
using System.Threading.Tasks;
using Kable.Core;
using Kable.Exceptions;
using Kable.Observability;

public sealed partial class KableSession<TMessage>
{
    /// <summary>
    /// Outbound Writer Pump Loop.
    /// Serializes access to PipeWriter, prioritizes urgent messages, and batches flush calls.
    /// </summary>
    private async Task OutboundPumpLoopAsync()
    {
        var output = _context!.Output;
        var token = _lifecycle.SessionToken;
        var commandsToComplete = new List<Outbound.OutboundCommand<TMessage>>(32);

        try
        {
            while (!token.IsCancellationRequested)
            {
                if (!_outboundQueue.TryDequeue(out var cmd))
                {
                    if (!await _outboundQueue.WaitToReadAsync(token).ConfigureAwait(false)) break;
                    if (!_outboundQueue.TryDequeue(out cmd)) continue;
                }

                if (cmd.IsCanceled)
                {
                    cmd.TrySetCanceled(cmd.CancellationToken);
                    continue;
                }

                commandsToComplete.Clear();
                commandsToComplete.Add(cmd);
                try
                {
                    EncodeOutboundBatch(output, cmd, commandsToComplete);
                    if (!await FlushOutboundBatchAsync(output, commandsToComplete, token).ConfigureAwait(false))
                    {
                        break;
                    }
                }
                finally { commandsToComplete.Clear(); }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal cooperative exit
        }
        catch (Exception ex)
        {
            _observer?.OnPacketTrace(new PacketTraceRecord(
                DateTime.UtcNow, PacketDirection.Tx, TrafficKind.SpontaneousAlarm,
                "IO_FLUSH_ERROR", ReadOnlyMemory<byte>.Empty, ex.Message, TimeSpan.Zero, LogLevel.Error));
        }
        finally
        {
            OnConnectionClosed();
        }
    }

    private void EncodeOutboundBatch(
        PipeWriter output,
        Outbound.OutboundCommand<TMessage> primary,
        List<Outbound.OutboundCommand<TMessage>> batch)
    {
        try
        {
            _codec.Encode(primary.Message, output);
            DrainLaneToBatch(output, batch, urgent: true);
            DrainLaneToBatch(output, batch, urgent: false);
        }
        catch (Exception encodeEx)
        {
            var translated = TranslateOutboundException(encodeEx, "Transport disconnected or closed during encoding/writing.");
            FailBatch(batch, translated);
            throw;
        }
    }

    private void DrainLaneToBatch(PipeWriter output, List<Outbound.OutboundCommand<TMessage>> batch, bool urgent)
    {
        while ((urgent || batch.Count < 32) &&
            (urgent ? _outboundQueue.TryDequeueUrgent(out var next) : _outboundQueue.TryDequeueNormal(out next)))
        {
            if (next.IsCanceled)
            {
                next.TrySetCanceled(next.CancellationToken);
                continue;
            }
            batch.Add(next);
            _codec.Encode(next.Message, output);
        }
    }

    private async Task<bool> FlushOutboundBatchAsync(
        PipeWriter output,
        List<Outbound.OutboundCommand<TMessage>> batch,
        CancellationToken token)
    {
        try
        {
            var flushResult = await output.FlushAsync(token).ConfigureAwait(false);
            if (flushResult.IsCanceled)
            {
                FailBatch(batch, new DeviceDisconnectedException("Hardware connection closed during outbound flush."));
                return false;
            }

            if (flushResult.IsCompleted)
            {
                FailBatch(batch, new DeviceDisconnectedException("Transport output pipe completed during flush."));
                return false;
            }

            foreach (var c in batch)
            {
                c.NotifySent();
                c.TrySetResult(true);
            }
            _healthTracker.RecordTx(batch.Count);
            return true;
        }
        catch (OperationCanceledException ocex)
        {
            FailBatch(batch, new DeviceDisconnectedException("Hardware connection closed during outbound flush.", ocex));
            return false;
        }
        catch (Exception flushEx)
        {
            FailBatch(batch, TranslateOutboundException(flushEx, "Transport disconnected during outbound flush."));
            throw;
        }
    }

    private static Exception TranslateOutboundException(Exception ex, string message) =>
        ex is InvalidOperationException ||
        ex is System.IO.IOException ||
        ex.InnerException is System.Net.Sockets.SocketException ||
        ex.InnerException is System.IO.IOException
            ? new DeviceDisconnectedException(message, ex)
            : ex;

    private static void FailBatch(List<Outbound.OutboundCommand<TMessage>> batch, Exception error)
    {
        foreach (var c in batch) c.TrySetException(error);
    }

}
