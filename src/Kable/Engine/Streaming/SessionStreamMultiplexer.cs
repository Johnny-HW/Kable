namespace Kable.Engine.Streaming;

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

/// <summary>
/// Multiplexes high-priority alarm and telemetry inbound channels into a single ordered async stream.
/// </summary>
internal sealed class SessionStreamMultiplexer<TMessage>
{
    private readonly ChannelReader<TMessage> _alarmReader;
    private readonly ChannelReader<TMessage> _telemetryReader;
    private readonly Func<Exception?> _getDisconnectReason;
    private readonly CancellationToken _sessionToken;

    internal SessionStreamMultiplexer(
        ChannelReader<TMessage> alarmReader,
        ChannelReader<TMessage> telemetryReader,
        Func<Exception?> getDisconnectReason,
        CancellationToken sessionToken)
    {
        _alarmReader = alarmReader ?? throw new ArgumentNullException(nameof(alarmReader));
        _telemetryReader = telemetryReader ?? throw new ArgumentNullException(nameof(telemetryReader));
        _getDisconnectReason = getDisconnectReason ?? throw new ArgumentNullException(nameof(getDisconnectReason));
        _sessionToken = sessionToken;
    }

    internal async IAsyncEnumerable<TMessage> GetStreamAsync([EnumeratorCancellation] CancellationToken ct = default)
    {
        var enumerator = GetStreamInternalAsync(ct).GetAsyncEnumerator(ct);
        try
        {
            while (true)
            {
                bool hasMore;
                try { hasMore = await enumerator.MoveNextAsync().ConfigureAwait(false); }
                catch (OperationCanceledException)
                {
                    CheckChannelFault();
                    throw;
                }

                if (!hasMore) break;
                yield return enumerator.Current;
            }
        }
        finally
        {
            await enumerator.DisposeAsync().ConfigureAwait(false);
        }

        CheckChannelFault();
    }

    internal async IAsyncEnumerable<TMessage> GetAlarmsAsync([EnumeratorCancellation] CancellationToken ct = default)
    {
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, _sessionToken);
        var token = linkedCts.Token;

        while (await _alarmReader.WaitToReadAsync(token).ConfigureAwait(false))
        {
            while (_alarmReader.TryRead(out var item))
            {
                yield return item;
            }
        }
    }

    private void CheckChannelFault()
    {
        var disconnectReason = _getDisconnectReason();
        if (disconnectReason != null) throw disconnectReason;
        StreamChannelWaiter<TMessage>.ThrowIfFaulted(_alarmReader);
        StreamChannelWaiter<TMessage>.ThrowIfFaulted(_telemetryReader);
    }

    private async IAsyncEnumerable<TMessage> GetStreamInternalAsync([EnumeratorCancellation] CancellationToken ct = default)
    {
        var streamCts = CancellationTokenSource.CreateLinkedTokenSource(ct, _sessionToken);
        var token = streamCts.Token;
        Task<bool>? pendingAlarmTask = null;
        Task<bool>? pendingTelemTask = null;

        try
        {
            while (!token.IsCancellationRequested)
            {
                while (_alarmReader.TryRead(out var alarm)) yield return alarm;
                if (_telemetryReader.TryRead(out var telemetry))
                {
                    yield return telemetry;
                    continue;
                }

                if (_alarmReader.Completion.IsFaulted) await _alarmReader.Completion.ConfigureAwait(false);
                if (_telemetryReader.Completion.IsFaulted) await _telemetryReader.Completion.ConfigureAwait(false);

                bool alarmCompleted = _alarmReader.Completion.IsCompleted;
                bool telemCompleted = _telemetryReader.Completion.IsCompleted;
                if (alarmCompleted && telemCompleted) break;

                token.ThrowIfCancellationRequested();

                if (StreamChannelWaiter<TMessage>.TryStartCompletedWait(
                    _alarmReader, alarmCompleted, ref pendingAlarmTask, token, out var alarmVt))
                {
                    if (await alarmVt.ConfigureAwait(false))
                    {
                        if (_alarmReader.TryRead(out var immediateAlarm)) yield return immediateAlarm;
                        continue;
                    }
                    alarmCompleted = true;
                }

                if (StreamChannelWaiter<TMessage>.TryStartCompletedWait(
                    _telemetryReader, telemCompleted, ref pendingTelemTask, token, out var telemVt))
                {
                    if (await telemVt.ConfigureAwait(false))
                    {
                        if (_telemetryReader.TryRead(out var immediateTelem)) yield return immediateTelem;
                        continue;
                    }
                    telemCompleted = true;
                }

                if (alarmCompleted && telemCompleted) break;

                var completedTask = pendingAlarmTask != null && pendingTelemTask != null
                    ? await Task.WhenAny(pendingAlarmTask, pendingTelemTask).ConfigureAwait(false)
                    : (pendingAlarmTask ?? pendingTelemTask)!;
                if (pendingAlarmTask == null || pendingTelemTask == null)
                {
                    await completedTask.ConfigureAwait(false);
                }

                token.ThrowIfCancellationRequested();
                if (completedTask.IsFaulted) await completedTask.ConfigureAwait(false);

                bool gotAlarm = _alarmReader.TryRead(out var pAlarm);
                if (gotAlarm) yield return pAlarm!;

                bool gotTelem = _telemetryReader.TryRead(out var pTelem);
                if (gotTelem) yield return pTelem!;

                if (!gotAlarm && !gotTelem)
                {
                    if (_alarmReader.Completion.IsFaulted) await _alarmReader.Completion.ConfigureAwait(false);
                    if (_telemetryReader.Completion.IsFaulted) await _telemetryReader.Completion.ConfigureAwait(false);
                    if (_alarmReader.Completion.IsCompleted && _telemetryReader.Completion.IsCompleted) break;
                }
            }
        }
        finally
        {
            await StreamChannelWaiter<TMessage>.CancelAndDrainAsync(streamCts, pendingAlarmTask, pendingTelemTask).ConfigureAwait(false);
        }

        token.ThrowIfCancellationRequested();
    }
}
