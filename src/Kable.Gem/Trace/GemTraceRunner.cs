namespace Kable.Gem.Trace;

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Kable.Exceptions;
using Kable.Gem.Data;
using Kable.Gem.Dialects;
using Kable.Gem.Models;
using Kable.Hsms.Secs2;
using Microsoft.Extensions.Logging;

internal sealed partial class GemTraceRunner
{
    private readonly object _ctsSync = new();
    private Action? _cancelCallback;
    private bool _cancelRequested;

    public GemTraceRunner(GemTraceDefinition definition)
    {
        Definition = definition;
    }

    public GemTraceDefinition Definition { get; }
    public Task? LoopTask { get; private set; }

    public void Start(
        GemVariableRegistry variables,
        GemClockService clock,
        GemDialectOptions dialect,
        TimeProvider timeProvider,
        Func<byte, byte, SecsItem?, bool, CancellationToken, Task<bool>> sendAsync,
        bool requireReply,
        Action<GemTraceSample> onSampled,
        Action<GemTraceRunner> onCompleted,
        ILogger? logger)
    {
        LoopTask = RunAsync(
            variables,
            clock,
            dialect,
            timeProvider,
            sendAsync,
            requireReply,
            onSampled,
            onCompleted,
            logger);
    }

    public void RequestCancel()
    {
        lock (_ctsSync)
        {
            _cancelRequested = true;
            _cancelCallback?.Invoke();
        }
    }

    private async Task RunAsync(
        GemVariableRegistry variables,
        GemClockService clock,
        GemDialectOptions dialect,
        TimeProvider timeProvider,
        Func<byte, byte, SecsItem?, bool, CancellationToken, Task<bool>> sendAsync,
        bool requireReply,
        Action<GemTraceSample> onSampled,
        Action<GemTraceRunner> onCompleted,
        ILogger? logger)
    {
        using var cts = new CancellationTokenSource();
        lock (_ctsSync)
        {
            if (_cancelRequested)
            {
                onCompleted(this);
                return;
            }

            _cancelCallback = cts.Cancel;
        }

        CancellationToken ct = cts.Token;
        List<GemTraceSample> batch = new((int)Math.Min(Definition.ReportingGroupSize, 64));

        try
        {
            using var timer = new PeriodicTimer(Definition.Period, timeProvider);
            for (uint sampleNum = 1; sampleNum <= Definition.TotalSamples; sampleNum++)
            {
                if (!await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
                {
                    break;
                }

                GemTraceSample sample = CaptureSample(variables, clock, Definition, sampleNum);
                onSampled(sample);
                batch.Add(sample);

                if ((uint)batch.Count >= Definition.ReportingGroupSize || sampleNum == Definition.TotalSamples)
                {
                    SecsItem body = BuildS6F1Body(Definition.Trid, dialect.IdFormat, batch);
                    batch.Clear();
                    _ = await sendAsync(6, 1, body, requireReply, ct).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is DeviceDisconnectedException or ObjectDisposedException or TimeoutException or IOException)
        {
            if (logger is not null)
            {
                LogTraceStoppedOnTransport(logger, ex, Definition.Trid);
            }
        }
        catch (Exception ex)
        {
            if (logger is not null)
            {
                LogTraceLoopFailed(logger, ex, Definition.Trid);
            }
        }
        finally
        {
            lock (_ctsSync)
            {
                _cancelCallback = null;
                _cancelRequested = true;
            }

            onCompleted(this);
        }
    }

    private static GemTraceSample CaptureSample(
        GemVariableRegistry variables,
        GemClockService clock,
        GemTraceDefinition def,
        uint sampleNumber)
    {
        string stime = clock.FormatTime();
        SecsItem[] values = new SecsItem[def.Svids.Count];
        for (int i = 0; i < def.Svids.Count; i++)
        {
            values[i] = variables.TryGetValue(def.Svids[i], out SecsItem? value) && value is not null
                ? value
                : SecsItem.L();
        }

        return new GemTraceSample(def.Trid, sampleNumber, stime, values);
    }

    private static SecsItem BuildS6F1Body(GemId trid, GemIdFormat idFormat, List<GemTraceSample> batch)
    {
        GemTraceSample last = batch[batch.Count - 1];
        int totalValues = 0;
        for (int i = 0; i < batch.Count; i++)
        {
            totalValues += batch[i].Values.Count;
        }

        SecsItem[] flatValues = new SecsItem[totalValues];
        int offset = 0;
        for (int i = 0; i < batch.Count; i++)
        {
            IReadOnlyList<SecsItem> sampleValues = batch[i].Values;
            for (int v = 0; v < sampleValues.Count; v++)
            {
                flatValues[offset++] = sampleValues[v];
            }
        }

        return SecsItem.L(
            GemIdCodec.Encode(trid, idFormat),
            SecsItem.U4(last.SampleNumber),
            SecsItem.A(last.SampleTime),
            SecsItem.L(flatValues));
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "FDC trace {Trid} stopped due to transport or timeout condition.")]
    private static partial void LogTraceStoppedOnTransport(ILogger logger, Exception ex, GemId trid);

    [LoggerMessage(Level = LogLevel.Warning, Message = "FDC trace {Trid} loop failed unexpectedly.")]
    private static partial void LogTraceLoopFailed(ILogger logger, Exception ex, GemId trid);
}
