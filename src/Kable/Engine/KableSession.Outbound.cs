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
                    if (!await _outboundQueue.WaitToReadAsync(token).ConfigureAwait(false))
                    {
                        break;
                    }

                    if (!_outboundQueue.TryDequeue(out cmd))
                    {
                        continue;
                    }
                }

                // If primary command was canceled while waiting in queue, skip transmission completely
                if (cmd.IsCanceled)
                {
                    cmd.TrySetCanceled(cmd.CancellationToken);
                    continue;
                }

                // 2. Encode primary and batched messages inside safe bulkhead
                commandsToComplete.Clear();
                commandsToComplete.Add(cmd);
                try
                {
                    _codec.Encode(cmd.Message, output);

                    // 3. Batching: drain any currently pending messages before triggering syscall flush
                    while (_outboundQueue.TryDequeueUrgent(out var queuedUrgent))
                    {
                        if (queuedUrgent.IsCanceled)
                        {
                            queuedUrgent.TrySetCanceled(queuedUrgent.CancellationToken);
                            continue;
                        }
                        commandsToComplete.Add(queuedUrgent);
                        _codec.Encode(queuedUrgent.Message, output);
                    }

                    while (commandsToComplete.Count < 32 && _outboundQueue.TryDequeueNormal(out var queuedNormal))
                    {
                        if (queuedNormal.IsCanceled)
                        {
                            queuedNormal.TrySetCanceled(queuedNormal.CancellationToken);
                            continue;
                        }
                        commandsToComplete.Add(queuedNormal);
                        _codec.Encode(queuedNormal.Message, output);
                    }
                }
                catch (Exception encodeEx)
                {
                    Exception translatedEx = encodeEx;
                    if (encodeEx is InvalidOperationException ||
                        encodeEx is System.IO.IOException ||
                        encodeEx.InnerException is System.Net.Sockets.SocketException ||
                        encodeEx.InnerException is System.IO.IOException)
                    {
                        translatedEx = new DeviceDisconnectedException("Transport disconnected or closed during encoding/writing.", encodeEx);
                    }

                    foreach (var c in commandsToComplete)
                    {
                        c.TrySetException(translatedEx);
                    }
                    throw;
                }

                // 4. Single consolidated FlushAsync
                try
                {
                    var flushResult = await output.FlushAsync(token).ConfigureAwait(false);
                    if (flushResult.IsCanceled)
                    {
                        var discEx = new DeviceDisconnectedException("Hardware connection closed during outbound flush.");
                        foreach (var c in commandsToComplete)
                        {
                            c.TrySetException(discEx);
                        }
                        break;
                    }

                    if (flushResult.IsCompleted)
                    {
                        var discEx = new DeviceDisconnectedException("Transport output pipe completed during flush.");
                        foreach (var c in commandsToComplete)
                        {
                            c.TrySetException(discEx);
                        }
                        break;
                    }

                    foreach (var c in commandsToComplete)
                    {
                        c.NotifySent();
                        c.TrySetResult(true);
                    }
                    _healthTracker.RecordTx(commandsToComplete.Count);
                }
                catch (OperationCanceledException ocex)
                {
                    var discEx = new DeviceDisconnectedException("Hardware connection closed during outbound flush.", ocex);
                    foreach (var c in commandsToComplete)
                    {
                        c.TrySetException(discEx);
                    }
                    break;
                }
                catch (Exception flushEx)
                {
                    Exception translatedEx = flushEx;
                    if (flushEx is InvalidOperationException ||
                        flushEx is System.IO.IOException ||
                        flushEx.InnerException is System.Net.Sockets.SocketException ||
                        flushEx.InnerException is System.IO.IOException)
                    {
                        translatedEx = new DeviceDisconnectedException("Transport disconnected during outbound flush.", flushEx);
                    }

                    foreach (var c in commandsToComplete)
                    {
                        c.TrySetException(translatedEx);
                    }
                    throw;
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

}
