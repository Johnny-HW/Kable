namespace Kable.Eda.E134;

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using Kable.Eda.E132;

/// <summary>
/// Manages SEMI E134 Data Collection Plans (DCP), periodic trace sampling, event/exception triggers, and report streaming.
/// </summary>
[SuppressMessage(
    "IDisposableAnalyzers.Correctness",
    "IDISP006:Implement IDisposable",
    Justification = "E134DataCollectionManager implements IAsyncDisposable and disposes active trace runners asynchronously.")]
public sealed class E134DataCollectionManager : IAsyncDisposable
{
    private readonly E132SessionManager _sessions;
    private readonly E134Options _options;
    private readonly TimeProvider _timeProvider;
    private readonly E134ReportSubscriptionBroker _broker;
    private readonly E134PlanRegistry _registry = new();
    private Func<string, E134ParameterSample?> _parameterSampler;
    private int _disposed;

    public E134DataCollectionManager(
        E132SessionManager sessions,
        Func<string, E134ParameterSample?>? parameterSampler = null,
        E134Options? options = null)
    {
        _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
        _options = options ?? new E134Options();
        _options.Validate();
        _timeProvider = _options.TimeProvider ?? TimeProvider.System;
        _broker = new E134ReportSubscriptionBroker(_options.ReportChannelCapacity);
        _parameterSampler = parameterSampler ?? (static id => new E134ParameterSample(id, null));
    }

    internal void SetParameterSampler(Func<string, E134ParameterSample?> sampler)
    {
        ArgumentNullException.ThrowIfNull(sampler);
        Volatile.Write(ref _parameterSampler, sampler);
    }

    public E134PlanResult DefinePlan(string sessionId, E134DataCollectionPlan plan)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(plan);

        if (!E134PlanValidator.TryAuthorizeControl(_sessions, sessionId, E132Role.DataCollection, out E132Session? session, out E134PlanResult? authError))
        {
            return authError!;
        }

        if (!E134PlanValidator.ValidatePlan(plan, _options.MinSamplingInterval, out string? validationError))
        {
            return new E134PlanResult(false, E134StatusCode.InvalidRequest, validationError);
        }

        return _registry.Define(plan, session!.ClientId, _timeProvider.GetUtcNow());
    }

    public Task<E134PlanResult> ActivatePlanAsync(string sessionId, string planId, CancellationToken ct = default)
    {
        ThrowIfDisposed();
        ct.ThrowIfCancellationRequested();

        if (!E134PlanValidator.TryAuthorizeControl(_sessions, sessionId, E132Role.DataCollection, out _, out E134PlanResult? authError))
        {
            return Task.FromResult(authError!);
        }

        if (string.IsNullOrWhiteSpace(planId))
        {
            return Task.FromResult(new E134PlanResult(false, E134StatusCode.InvalidRequest, "PlanId cannot be empty."));
        }

        E134PlanResult result = _registry.Activate(
            planId,
            _options.MaxActivePlans,
            _timeProvider,
            (id, tr) => new E134TraceRunner(id, tr, _timeProvider, SampleParameter, EmitReport));
        return Task.FromResult(result);
    }

    public async Task<E134PlanResult> DeactivatePlanAsync(string sessionId, string planId, CancellationToken ct = default)
    {
        ThrowIfDisposed();
        ct.ThrowIfCancellationRequested();

        if (!E134PlanValidator.TryAuthorizeControl(_sessions, sessionId, E132Role.DataCollection, out _, out E134PlanResult? authError))
        {
            return authError!;
        }

        if (string.IsNullOrWhiteSpace(planId))
        {
            return new E134PlanResult(false, E134StatusCode.InvalidRequest, "PlanId cannot be empty.");
        }

        if (!_registry.TryDeactivate(planId, out List<E134TraceRunner> runners, out E134PlanStatus? status))
        {
            return new E134PlanResult(false, E134StatusCode.PlanNotFound, $"Plan '{planId}' not found.");
        }

        for (int i = 0; i < runners.Count; i++)
        {
            await runners[i].StopAsync(flushPending: true).ConfigureAwait(false);
        }

        return new E134PlanResult(true, E134StatusCode.Ok, Plan: status);
    }

    public async Task<E134PlanResult> DeletePlanAsync(string sessionId, string planId, CancellationToken ct = default)
    {
        ThrowIfDisposed();
        ct.ThrowIfCancellationRequested();

        if (!E134PlanValidator.TryAuthorizeControl(_sessions, sessionId, E132Role.DataCollection, out _, out E134PlanResult? authError))
        {
            return authError!;
        }

        if (string.IsNullOrWhiteSpace(planId))
        {
            return new E134PlanResult(false, E134StatusCode.InvalidRequest, "PlanId cannot be empty.");
        }

        if (!_registry.TryDelete(planId, out List<E134TraceRunner> runners, out E134PlanStatus? status))
        {
            return new E134PlanResult(false, E134StatusCode.PlanNotFound, $"Plan '{planId}' not found.");
        }

        for (int i = 0; i < runners.Count; i++)
        {
            await runners[i].StopAsync(flushPending: false).ConfigureAwait(false);
        }

        return new E134PlanResult(true, E134StatusCode.Ok, Plan: status);
    }

    public E134DataCollectionPlan? GetPlan(string sessionId, string planId)
    {
        ThrowIfDisposed();
        E134PlanValidator.RequireAuthorizedRead(_sessions, sessionId);
        return _registry.GetPlan(planId);
    }

    public IReadOnlyList<E134PlanStatus> GetPlans(string sessionId)
    {
        ThrowIfDisposed();
        E134PlanValidator.RequireAuthorizedRead(_sessions, sessionId);
        return _registry.GetStatuses();
    }

    public IAsyncEnumerable<E134DataCollectionReport> SubscribeReportsAsync(
        string sessionId,
        string? planId = null,
        CancellationToken ct = default)
    {
        ThrowIfDisposed();
        E134PlanValidator.RequireAuthorizedRead(_sessions, sessionId);
        return _broker.SubscribeAsync(sessionId, planId, ct);
    }

    public Task PublishEventAsync(
        string eventId,
        IReadOnlyDictionary<string, E134ParameterSample>? parameterOverrides = null,
        CancellationToken ct = default)
    {
        ThrowIfDisposed();
        ct.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(eventId);
        E134TriggerDispatcher.DispatchEvent(
            _registry.Entries,
            _registry.SyncRoot,
            _timeProvider,
            SampleParameter,
            EmitReport,
            eventId,
            parameterOverrides);
        return Task.CompletedTask;
    }

    public Task PublishExceptionAsync(
        string exceptionId,
        string message,
        int severityCode,
        bool isActive,
        CancellationToken ct = default)
    {
        ThrowIfDisposed();
        ct.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(exceptionId);
        E134TriggerDispatcher.DispatchException(
            _registry.Entries,
            _registry.SyncRoot,
            _timeProvider,
            EmitReport,
            exceptionId,
            message,
            severityCode,
            isActive);
        return Task.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        List<E134TraceRunner> runners = _registry.DrainAllForDispose();
        for (int i = 0; i < runners.Count; i++)
        {
            await runners[i].DisposeAsync().ConfigureAwait(false);
        }

        _broker.CompleteAll();
    }

    private E134ParameterSample? SampleParameter(string parameterId)
        => Volatile.Read(ref _parameterSampler)(parameterId);

    private void EmitReport(E134DataCollectionReport report)
        => _broker.Publish(report, sessionId =>
        {
            _ = _sessions.TryAuthorize(sessionId, E132Role.ReadOnly, out _, out E132RejectReason reason);
            return reason;
        });

    private void ThrowIfDisposed()
        => ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
}
