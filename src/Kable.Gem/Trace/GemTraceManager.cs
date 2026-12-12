namespace Kable.Gem.Trace;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Abstractions;
using Kable.Gem.Data;
using Kable.Gem.Dialects;
using Kable.Gem.Models;
using Kable.Hsms.Secs2;
using Microsoft.Extensions.Logging;

/// <summary>
/// Manages SEMI E30 FDC periodic trace sampling (S2F23/24) and S6F1 trace data transmission.
/// </summary>
public sealed class GemTraceManager : IAsyncDisposable
{
    private readonly object _sync = new();
    private readonly GemVariableRegistry _variables;
    private readonly GemClockService _clock;
    private readonly Func<byte, byte, SecsItem?, bool, CancellationToken, Task<bool>> _sendAsync;
    private readonly GemDialectOptions _dialect;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger? _logger;
    private readonly Dictionary<GemId, GemTraceRunner> _traces = [];
    private readonly HashSet<GemTraceRunner> _running = [];
    private int _disposed;

    public GemTraceManager(
        GemVariableRegistry variables,
        GemClockService clock,
        Func<byte, byte, SecsItem?, bool, CancellationToken, Task<bool>> sendMessageAsync,
        GemDialectOptions? dialect = null,
        TimeProvider? timeProvider = null,
        ILogger? logger = null)
    {
        _variables = variables ?? throw new ArgumentNullException(nameof(variables));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _sendAsync = sendMessageAsync ?? throw new ArgumentNullException(nameof(sendMessageAsync));
        _dialect = dialect ?? variables.Dialect;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger;
    }

    public GemTraceManager(
        GemVariableRegistry variables,
        GemClockService clock,
        IGemTransport transport,
        GemDialectOptions? dialect = null,
        TimeProvider? timeProvider = null,
        ILogger? logger = null)
        : this(variables, clock, CreateTransportSender(transport ?? throw new ArgumentNullException(nameof(transport))), dialect, timeProvider, logger)
    {
    }

    public int MaxActiveTraces { get; set; } = 32;
    public int MaxSvidsPerTrace { get; set; } = 256;
    public bool RequireReply { get; set; } = true;

    public int ActiveTraceCount
    {
        get
        {
            lock (_sync)
            {
                return _traces.Count;
            }
        }
    }

    public event EventHandler<GemTraceSample>? Sampled;

    public bool TryGetTrace(GemId trid, out GemTraceDefinition? definition)
    {
        lock (_sync)
        {
            if (_traces.TryGetValue(ResolveTraceIdLocked(trid), out GemTraceRunner? runner))
            {
                definition = runner.Definition;
                return true;
            }
        }

        definition = null;
        return false;
    }

    public IReadOnlyList<GemTraceDefinition> GetActiveTraces()
    {
        lock (_sync)
        {
            GemTraceDefinition[] result = new GemTraceDefinition[_traces.Count];
            int idx = 0;
            foreach (GemTraceRunner runner in _traces.Values)
            {
                result[idx++] = runner.Definition;
            }

            return result;
        }
    }

    public GemTraceAck InitializeTrace(
        GemId trid,
        string dsper,
        uint totalSamples,
        uint reportingGroupSize,
        IReadOnlyList<GemId> svids)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(svids);

        if (totalSamples == 0)
        {
            _ = CancelTrace(trid);
            return GemTraceAck.Ok;
        }

        if (!GemTracePeriodParser.TryParse(dsper, out TimeSpan period) || period <= TimeSpan.Zero)
        {
            return GemTraceAck.InvalidPeriod;
        }

        return InitializeTrace(new GemTraceDefinition(trid, period, totalSamples, reportingGroupSize, svids));
    }

    public GemTraceAck InitializeTrace(GemTraceDefinition definition)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(definition);

        if (definition.TotalSamples == 0)
        {
            _ = CancelTrace(definition.Trid);
            return GemTraceAck.Ok;
        }

        if (definition.Period <= TimeSpan.Zero) return GemTraceAck.InvalidPeriod;
        if (definition.ReportingGroupSize == 0 || definition.ReportingGroupSize > definition.TotalSamples) return GemTraceAck.InvalidRepgsz;
        if (definition.Svids.Count > MaxSvidsPerTrace) return GemTraceAck.TooManySvids;

        GemId[] resolvedSvids = new GemId[definition.Svids.Count];
        for (int i = 0; i < definition.Svids.Count; i++)
        {
            GemId svid = ResolveSvid(definition.Svids[i]);
            if (!_variables.TryGetDefinition(svid, out GemVariableDefinition? varDef) || varDef!.Kind != GemVariableKind.Svid)
            {
                return GemTraceAck.UnknownSvid;
            }

            resolvedSvids[i] = svid;
        }

        GemTraceRunner runner;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            GemId resolvedTrid = ResolveTraceIdLocked(definition.Trid);
            bool isReplacing = _traces.ContainsKey(resolvedTrid);
            if (!isReplacing && _traces.Count >= MaxActiveTraces)
            {
                return GemTraceAck.TooManyTraces;
            }

            if (isReplacing && _traces.Remove(resolvedTrid, out GemTraceRunner? replaced))
            {
                replaced.RequestCancel();
            }

            runner = new GemTraceRunner(definition with { Trid = resolvedTrid, Svids = resolvedSvids });
            _traces[resolvedTrid] = runner;
            _running.Add(runner);
        }

        runner.Start(
            _variables, _clock, _dialect, _timeProvider, _sendAsync, RequireReply,
            sample => Sampled?.Invoke(this, sample), OnRunnerCompleted, _logger);
        return GemTraceAck.Ok;
    }

    public bool CancelTrace(GemId trid)
    {
        lock (_sync)
        {
            if (!_traces.Remove(ResolveTraceIdLocked(trid), out GemTraceRunner? existing))
            {
                return false;
            }

            existing.RequestCancel();
            return true;
        }
    }

    public async Task StopAllAsync(CancellationToken ct = default)
    {
        GemTraceRunner[] snapshot;
        lock (_sync)
        {
            if (_running.Count == 0)
            {
                _traces.Clear();
                return;
            }

            snapshot = new GemTraceRunner[_running.Count];
            _running.CopyTo(snapshot);
            _traces.Clear();
            for (int i = 0; i < snapshot.Length; i++)
            {
                snapshot[i].RequestCancel();
            }
        }

        for (int i = 0; i < snapshot.Length; i++)
        {
            Task? loopTask = snapshot[i].LoopTask;
            if (loopTask is not null)
            {
                try
                {
                    await loopTask.WaitAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                }
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await StopAllAsync(CancellationToken.None).ConfigureAwait(false);
    }

    private void OnRunnerCompleted(GemTraceRunner runner)
    {
        lock (_sync)
        {
            if (_traces.TryGetValue(runner.Definition.Trid, out GemTraceRunner? current) && ReferenceEquals(current, runner))
            {
                _traces.Remove(runner.Definition.Trid);
            }

            _running.Remove(runner);
        }
    }

    private GemId ResolveTraceIdLocked(GemId trid)
        => GemIdCodec.Resolve(trid, _dialect.IdFormat, id => _traces.ContainsKey(id));

    private GemId ResolveSvid(GemId svid)
        => GemIdCodec.Resolve(svid, _dialect.IdFormat, id => _variables.TryGetDefinition(id, out _));

    private static Func<byte, byte, SecsItem?, bool, CancellationToken, Task<bool>> CreateTransportSender(IGemTransport transport)
        => async (stream, function, body, replyExpected, ct) =>
        {
            _ = await transport.SendPrimaryAsync(stream, function, body, replyExpected, ct).ConfigureAwait(false);
            return true;
        };
}
