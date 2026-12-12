namespace Kable.Eda.E134;

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// Drives periodic <see cref="TimeProvider"/>-based parameter sampling for an active <see cref="E134TraceRequest"/>.
/// </summary>
[SuppressMessage(
    "IDisposableAnalyzers.Correctness",
    "IDISP006:Implement IDisposable",
    Justification = "E134TraceRunner implements IAsyncDisposable and disposes its TimeProvider timer asynchronously.")]
internal sealed class E134TraceRunner : IAsyncDisposable
{
    private readonly object _sync = new();
    private readonly string _planId;
    private readonly E134TraceRequest _request;
    private readonly TimeProvider _timeProvider;
    private readonly Func<string, E134ParameterSample?> _sampleParameter;
    private readonly Action<E134DataCollectionReport> _emitReport;
    private readonly List<E134TraceSample> _groupBuffer;
    private readonly ITimer _timer;

    private int _sampleCount;
    private bool _stopped;

    public E134TraceRunner(
        string planId,
        E134TraceRequest request,
        TimeProvider timeProvider,
        Func<string, E134ParameterSample?> sampleParameter,
        Action<E134DataCollectionReport> emitReport)
    {
        _planId = planId;
        _request = request;
        _timeProvider = timeProvider;
        _sampleParameter = sampleParameter;
        _emitReport = emitReport;
        _groupBuffer = new List<E134TraceSample>(Math.Max(1, request.ReportGroupSize));
        _timer = _timeProvider.CreateTimer(OnTick, this, request.SamplingInterval, request.SamplingInterval);
    }

    public async ValueTask StopAsync(bool flushPending)
    {
        E134DataCollectionReport? pendingReport = null;
        lock (_sync)
        {
            if (_stopped)
            {
                return;
            }

            _stopped = true;
            _ = _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            if (flushPending && _groupBuffer.Count > 0)
            {
                pendingReport = DrainBufferLocked(_timeProvider.GetUtcNow());
            }
        }

        await _timer.DisposeAsync().ConfigureAwait(false);
        if (pendingReport is not null)
        {
            _emitReport(pendingReport);
        }
    }

    public ValueTask DisposeAsync() => StopAsync(flushPending: false);

    private static void OnTick(object? state)
        => ((E134TraceRunner)state!).SampleTick();

    private void SampleTick()
    {
        E134DataCollectionReport? reportToEmit = null;
        lock (_sync)
        {
            if (_stopped)
            {
                return;
            }

            if (_request.TotalSamples > 0 && _sampleCount >= _request.TotalSamples)
            {
                _stopped = true;
                _ = _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                return;
            }

            _sampleCount++;
            DateTimeOffset now = _timeProvider.GetUtcNow();
            int paramCount = _request.ParameterIds.Count;
            E134ParameterSample[] values = new E134ParameterSample[paramCount];
            for (int i = 0; i < paramCount; i++)
            {
                string paramId = _request.ParameterIds[i];
                values[i] = _sampleParameter(paramId) ?? new E134ParameterSample(paramId, null);
            }

            _groupBuffer.Add(new E134TraceSample(_sampleCount, now, values));

            bool reachedTotal = _request.TotalSamples > 0 && _sampleCount >= _request.TotalSamples;
            if (_groupBuffer.Count >= _request.ReportGroupSize || reachedTotal)
            {
                reportToEmit = DrainBufferLocked(now);
            }

            if (reachedTotal)
            {
                _stopped = true;
                _ = _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            }
        }

        if (reportToEmit is not null)
        {
            _emitReport(reportToEmit);
        }
    }

    private E134DataCollectionReport DrainBufferLocked(DateTimeOffset timestamp)
    {
        E134TraceSample[] batch = [.. _groupBuffer];
        _groupBuffer.Clear();
        return new E134DataCollectionReport(
            _planId,
            E134ReportKind.Trace,
            timestamp,
            _request.TraceId,
            TraceSamples: batch);
    }
}
