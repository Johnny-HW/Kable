namespace Kable.Engine.Alarms;

using System;
using System.Collections.Generic;
using System.Threading.Channels;
using System.Threading;
using System.Threading.Tasks;
using Kable.Core;
using Kable.Exceptions;
using Kable.Observability;

internal sealed class AlarmSpoolWorker<TMessage>
{
    private readonly KableSessionOptions<TMessage> _sessionOptions;
    private readonly ICommObserver? _observer;
    private readonly Action<Exception> _onFailure;
    private readonly Channel<TMessage>? _queue;
    private long _spoolStoredCount, _spoolInDoubtCount, _spoolUnprocessedCount;
    internal Task Completion { get; private set; } = Task.CompletedTask;
    internal AlarmSpoolSummary Summary => new(Volatile.Read(ref _spoolStoredCount),
        Volatile.Read(ref _spoolInDoubtCount), Volatile.Read(ref _spoolUnprocessedCount));

    internal AlarmSpoolWorker(KableSessionOptions<TMessage> options, ICommObserver? observer, Action<Exception> onFailure)
    {
        _sessionOptions = options; _observer = observer; _onFailure = onFailure;
        if (options.AlarmOverflowMode != AlarmOverflowMode.SpoolToStorage) return;
        if (options.OnAlarmOverflowAsync == null)
            throw new InvalidOperationException("SpoolToStorage requires OnAlarmOverflowAsync.");
        _queue = Channel.CreateBounded<TMessage>(new BoundedChannelOptions(options.AlarmSpoolQueueCapacity)
        { FullMode = BoundedChannelFullMode.Wait, SingleReader = true, AllowSynchronousContinuations = false });
    }
    internal bool TryEnqueue(TMessage message) => _queue?.Writer.TryWrite(message) == true;
    internal void Complete() => _queue?.Writer.TryComplete();
    internal void Start(CancellationToken token) => Completion = Task.Run(() => RunAsync(token), CancellationToken.None);

    /// <summary>
    /// Background worker loop for persisting overflowed alarms to external storage.
    /// Decouples persistence I/O from the inbound dispatch loop to prevent blocking normal request-response routing.
    /// Passes a CancellationToken with AlarmSpoolTimeout to the callback.
    /// Uses a single overall drain timeout on shutdown and tracks Stored, InDoubt, and Unprocessed alarm counts.
    /// </summary>
    private async Task RunAsync(CancellationToken token)
    {
        if (_queue == null || _sessionOptions.OnAlarmOverflowAsync == null) return;

        var reader = _queue.Reader;
        try
        {
            while (!token.IsCancellationRequested)
            {
                if (!await reader.WaitToReadAsync(token).ConfigureAwait(false)) break;

                while (reader.TryRead(out var msg))
                {
                    if (!await TrySpoolSingleAlarmAsync(msg, token).ConfigureAwait(false)) return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal session shutdown
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _onFailure(ex);
        }
        finally
        {
            await DrainResidualAlarmsAsync(reader).ConfigureAwait(false);
        }
    }

    private async Task<bool> TrySpoolSingleAlarmAsync(TMessage msg, CancellationToken token)
    {
        using var spoolCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        if (_sessionOptions.AlarmSpoolTimeout > TimeSpan.Zero)
        {
            spoolCts.CancelAfter(_sessionOptions.AlarmSpoolTimeout);
        }

        bool success;
        try
        {
            success = await _sessionOptions.OnAlarmOverflowAsync!(msg, spoolCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            Interlocked.Increment(ref _spoolInDoubtCount);
            TraceSpool("ALARM_SPOOL_IN_DOUBT",
                $"Alarm storage was canceled mid-flight during session shutdown for alarm ({msg}). Marked as In-Doubt.",
                TimeSpan.Zero, LogLevel.Warning);
            return false;
        }
        catch (OperationCanceledException) when (spoolCts.IsCancellationRequested)
        {
            Interlocked.Increment(ref _spoolInDoubtCount);
            var msgText = $"Alarm persistence timed out after {_sessionOptions.AlarmSpoolTimeout.TotalMilliseconds:F0}ms for alarm ({msg}). Aborting session.";
            TraceSpool("ALARM_SPOOL_TIMEOUT", msgText, _sessionOptions.AlarmSpoolTimeout, LogLevel.Critical);
            _onFailure(new AlarmBufferOverflowException(
                $"Alarm storage persistence timed out after {_sessionOptions.AlarmSpoolTimeout.TotalMilliseconds:F0}ms for alarm ({msg}). Aborting session."));
            return false;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Interlocked.Increment(ref _spoolUnprocessedCount);
            TraceSpool("ALARM_SPOOL_STORAGE_ERROR", $"Alarm storage persistence threw exception: {ex.Message}", TimeSpan.Zero, LogLevel.Critical);
            _onFailure(new AlarmBufferOverflowException(
                $"Alarm storage persistence threw exception for alarm ({msg}). Aborting session to prevent silent loss.", ex));
            return false;
        }

        if (!success)
        {
            Interlocked.Increment(ref _spoolUnprocessedCount);
            var abortEx = new AlarmBufferOverflowException($"Alarm storage handler reported failure persisting alarm ({msg}). Aborting session.");
            TraceSpool("ALARM_SPOOL_SAVE_FAILED", abortEx.Message, TimeSpan.Zero, LogLevel.Critical);
            _onFailure(abortEx);
            return false;
        }

        Interlocked.Increment(ref _spoolStoredCount);
        TraceSpool("ALARM_SPOOLED_TO_STORAGE", $"Spool worker successfully persisted alarm ({msg}) to external storage.", TimeSpan.Zero, LogLevel.Information);
        return true;
    }

    private async Task DrainResidualAlarmsAsync(ChannelReader<TMessage> reader)
    {
        if (_sessionOptions.UnspooledAlarmDrainPolicy == UnspooledAlarmDrainPolicy.DrainWithinTimeout)
        {
            using var overallDrainCts = new CancellationTokenSource(_sessionOptions.AlarmSpoolDrainTimeout);
            var drainToken = overallDrainCts.Token;

            while (reader.TryRead(out var residualMsg))
            {
                if (drainToken.IsCancellationRequested)
                {
                    Interlocked.Increment(ref _spoolUnprocessedCount);
                    continue;
                }

                try
                {
                    bool drained = await _sessionOptions.OnAlarmOverflowAsync!(residualMsg, drainToken).ConfigureAwait(false);
                    if (drained) Interlocked.Increment(ref _spoolStoredCount);
                    else Interlocked.Increment(ref _spoolUnprocessedCount);
                }
                catch (OperationCanceledException) { Interlocked.Increment(ref _spoolInDoubtCount); }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    System.Diagnostics.Debug.WriteLine($"[AlarmSpoolWorker] Residual drain error: {ex.Message}");
                    Interlocked.Increment(ref _spoolUnprocessedCount);
                }
            }
        }
        else
        {
            while (reader.TryRead(out _)) Interlocked.Increment(ref _spoolUnprocessedCount);
        }

        var summary = Summary;
        TraceSpool("ALARM_SPOOL_DRAIN_SUMMARY",
            $"Spool worker terminated. Summary: Stored={summary.StoredCount}, InDoubt={summary.InDoubtCount}, Unprocessed={summary.UnprocessedCount}",
            TimeSpan.Zero, summary.UnprocessedCount > 0 || summary.InDoubtCount > 0 ? LogLevel.Warning : LogLevel.Information);
    }

    private void TraceSpool(string tag, string detail, TimeSpan latency, LogLevel level)
        => _observer?.OnPacketTrace(new PacketTraceRecord(
            DateTime.UtcNow, PacketDirection.Rx, TrafficKind.SpontaneousAlarm,
            tag, ReadOnlyMemory<byte>.Empty, detail, latency, level));
}
