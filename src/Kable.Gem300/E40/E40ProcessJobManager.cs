namespace Kable.Gem300.E40;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem;
using Kable.Gem.Models;
using Kable.Gem.Routing;
using Kable.Gem300.Abstractions;
using Kable.Gem300.E39;
using Kable.Gem300.E87;
using Kable.Hsms.Secs2;

/// <summary>
/// SEMI E40 Process Job Management service handling Stream 16 (S16F5..S16F28), E39 projection, and semantic CEIDs.
/// </summary>
public sealed partial class E40ProcessJobManager
{
    private readonly E40Options _options;
    private readonly IGem300EventPublisher _events;
    private readonly TimeProvider _timeProvider;
    private readonly E40E39Adapter _e39Adapter;
    private readonly E40JobOperations _operations;
    private readonly E40JobCommandExecutor _executor;
    private readonly ConcurrentDictionary<string, E40ProcessJob> _jobs = new(StringComparer.Ordinal);
    private readonly object _sync = new();

    private Func<E40ControlCommandRequest, CancellationToken, Task<(bool Handled, E40ActionResult Result)>>? _controlJobHandler;
    private Func<E40ProcessJob, CancellationToken, Task>? _jobEndedObserver;

    public E40ProcessJobManager(
        E39ObjectServiceManager objectServices,
        IGemEngine? engine = null,
        E40Options? options = null,
        E87CarrierManager? carrierManager = null,
        TimeProvider? timeProvider = null)
        : this(
            (objectServices ?? throw new ArgumentNullException(nameof(objectServices))).Store,
            engine is not null ? new GemEngineEventPublisher(engine) : NullGem300EventPublisher.Instance,
            options,
            carrierManager,
            timeProvider)
    {
    }

    public E40ProcessJobManager(
        IE39ObjectStore objectStore,
        IGem300EventPublisher? eventPublisher = null,
        E40Options? options = null,
        E87CarrierManager? carrierManager = null,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(objectStore);
        _options = options ?? new E40Options();
        _events = eventPublisher ?? NullGem300EventPublisher.Instance;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _e39Adapter = new E40E39Adapter(objectStore);
        _operations = new E40JobOperations(
            _options,
            _e39Adapter,
            carrierManager,
            _jobs,
            EmitJobEventAsync,
            _sync);
        _executor = new E40JobCommandExecutor(
            _options,
            _jobs,
            EmitJobEventAsync,
            NotifyJobEndedAsync);
    }

    public E40Options Options => _options;

    public void RegisterHandlers(GemStreamRouter router)
    {
        ArgumentNullException.ThrowIfNull(router);
        RegisterGeneratedHandlers(router);
    }

    public bool TryGetJob(string processJobId, [NotNullWhen(true)] out E40ProcessJob? job)
    {
        if (string.IsNullOrEmpty(processJobId))
        {
            job = null;
            return false;
        }

        return _jobs.TryGetValue(processJobId, out job);
    }

    public IReadOnlyList<E40ProcessJob> GetAllJobs()
    {
        var list = new List<E40ProcessJob>(_jobs.Values);
        list.Sort(static (a, b) => string.Compare(a.ProcessJobId, b.ProcessJobId, StringComparison.Ordinal));
        return list;
    }

    public uint GetRemainingSpace()
    {
        int remaining = Math.Max(0, Math.Max(1, _options.MaxQueueCapacity) - _jobs.Count);
        return (uint)remaining;
    }

    public Task<(E40ActionResult Result, E40ProcessJob? Job)> CreateJobAsync(
        E40ProcessJobCreateRequest request,
        CancellationToken ct = default)
        => _operations.CreateJobAsync(request, _timeProvider, ct);

    public Task<(E40ActionResult Result, IReadOnlyList<string> CreatedIds)> MultiCreateJobsAsync(
        IReadOnlyList<E40ProcessJobCreateRequest> requests,
        CancellationToken ct = default)
        => _operations.MultiCreateJobsAsync(requests, _timeProvider, ct);

    public Task<(E40ActionResult Result, IReadOnlyList<string> DequeuedIds)> DequeueJobsAsync(
        IReadOnlyList<string> jobIds,
        CancellationToken ct = default)
        => _operations.DequeueJobsAsync(jobIds, ct);

    public Task<E40ActionResult> ExecuteCommandAsync(
        string processJobId,
        E40ProcessJobCommand command,
        CancellationToken ct = default)
        => _executor.ExecuteCommandAsync(processJobId, command, ct);

    public async Task<bool> CompleteSetupAsync(
        string processJobId,
        bool startImmediately = false,
        CancellationToken ct = default)
    {
        if (!_jobs.TryGetValue(processJobId, out E40ProcessJob? job) ||
            !job.StateMachine.TryCompleteSetup(startImmediately || job.ProcessStart, nameof(CompleteSetupAsync)))
        {
            return false;
        }

        if (job.State == E40ProcessJobState.Processing)
        {
            await EmitJobEventAsync(GemSemanticRoles.E40.ProcessJobStarted, job, ct).ConfigureAwait(false);
        }

        return true;
    }

    public async Task<bool> CompletePauseAsync(string processJobId, CancellationToken ct = default)
    {
        if (!_jobs.TryGetValue(processJobId, out E40ProcessJob? job) ||
            !job.StateMachine.TryCompletePause(nameof(CompletePauseAsync)))
        {
            return false;
        }

        await EmitJobEventAsync(GemSemanticRoles.E40.ProcessJobPaused, job, ct).ConfigureAwait(false);
        return true;
    }

    public async Task<bool> CompleteProcessAsync(string processJobId, CancellationToken ct = default)
    {
        if (!_jobs.TryGetValue(processJobId, out E40ProcessJob? job) ||
            !job.StateMachine.TryCompleteProcess(nameof(CompleteProcessAsync)))
        {
            return false;
        }

        if (_options.AutoCompleteTransientStates && job.StateMachine.TryComplete(nameof(CompleteProcessAsync)))
        {
            await EmitJobEventAsync(GemSemanticRoles.E40.ProcessJobCompleted, job, ct).ConfigureAwait(false);
            await NotifyJobEndedAsync(job, ct).ConfigureAwait(false);
        }

        return true;
    }

    public async Task<bool> FinishJobAsync(string processJobId, CancellationToken ct = default)
    {
        if (!_jobs.TryGetValue(processJobId, out E40ProcessJob? job))
        {
            return false;
        }

        E40ProcessJobState prev = job.State;
        if (!job.StateMachine.TryComplete(nameof(FinishJobAsync)))
        {
            return false;
        }

        string semanticEvent = prev switch
        {
            E40ProcessJobState.Aborting => GemSemanticRoles.E40.ProcessJobAborted,
            E40ProcessJobState.Stopping => GemSemanticRoles.E40.ProcessJobStopped,
            _ => GemSemanticRoles.E40.ProcessJobCompleted
        };

        await EmitJobEventAsync(semanticEvent, job, ct).ConfigureAwait(false);
        await NotifyJobEndedAsync(job, ct).ConfigureAwait(false);
        return true;
    }

    internal void SetControlJobIntegration(
        Func<E40ControlCommandRequest, CancellationToken, Task<(bool Handled, E40ActionResult Result)>>? commandHandler,
        Func<E40ProcessJob, CancellationToken, Task>? jobEndedObserver)
    {
        _controlJobHandler = commandHandler;
        _jobEndedObserver = jobEndedObserver;
    }

    [GemHandler(16, 5)]
    private async Task<SecsItem> HandleS16F5Async(SecsItem? body, CancellationToken ct)
    {
        E40ProcessJobCommandRequest req = E40SecsCodec.DecodeS16F5(body);
        E40ActionResult result = await ExecuteCommandAsync(req.ProcessJobId, req.Command, ct).ConfigureAwait(false);
        return E40SecsCodec.EncodeJobAck(req.ProcessJobId, result);
    }

    [GemHandler(16, 11)]
    private async Task<SecsItem> HandleS16F11Async(SecsItem? body, CancellationToken ct)
    {
        E40ProcessJobCreateRequest req = E40SecsCodec.DecodeS16F11(body);
        (E40ActionResult result, _) = await CreateJobAsync(req, ct).ConfigureAwait(false);
        return E40SecsCodec.EncodeJobAck(req.ProcessJobId, result);
    }

    [GemHandler(16, 15)]
    private async Task<SecsItem> HandleS16F15Async(SecsItem? body, CancellationToken ct)
    {
        (_, IReadOnlyList<E40ProcessJobCreateRequest> jobs) = E40SecsCodec.DecodeS16F15(body);
        (E40ActionResult result, IReadOnlyList<string> createdIds) = await MultiCreateJobsAsync(jobs, ct).ConfigureAwait(false);
        return E40SecsCodec.EncodeMultiJobAck(createdIds, result);
    }

    [GemHandler(16, 17)]
    private async Task<SecsItem> HandleS16F17Async(SecsItem? body, CancellationToken ct)
    {
        IReadOnlyList<string> jobIds = E40SecsCodec.DecodeS16F17(body);
        (E40ActionResult result, IReadOnlyList<string> dequeuedIds) = await DequeueJobsAsync(jobIds, ct).ConfigureAwait(false);
        return E40SecsCodec.EncodeMultiJobAck(dequeuedIds, result);
    }

    [GemHandler(16, 19)]
    private SecsItem HandleS16F19()
        => E40SecsCodec.EncodeS16F20(GetAllJobs());

    [GemHandler(16, 21)]
    private SecsItem HandleS16F21()
        => E40SecsCodec.EncodeS16F22(GetRemainingSpace());

    [GemHandler(16, 27)]
    private async Task<SecsItem> HandleS16F27Async(SecsItem? body, CancellationToken ct)
    {
        E40ControlCommandRequest req = E40SecsCodec.DecodeS16F27(body);
        if (_controlJobHandler is not null)
        {
            (bool handled, E40ActionResult cjResult) = await _controlJobHandler(req, ct).ConfigureAwait(false);
            if (handled)
            {
                return E40SecsCodec.EncodeJobAck(req.JobId, cjResult);
            }
        }

        if (Enum.TryParse<E40ProcessJobCommand>(req.Command, ignoreCase: true, out E40ProcessJobCommand pjCmd))
        {
            E40ActionResult pjResult = await ExecuteCommandAsync(req.JobId, pjCmd, ct).ConfigureAwait(false);
            return E40SecsCodec.EncodeJobAck(req.JobId, pjResult);
        }

        return E40SecsCodec.EncodeJobAck(
            req.JobId,
            E40ActionResult.Fail(Gem300ErrorCodes.CannotPerformNow, $"Unsupported command '{req.Command}' for '{req.JobId}'."));
    }

    private Task EmitJobEventAsync(string semanticRole, E40ProcessJob job, CancellationToken ct)
    {
        var vars = new Dictionary<string, SecsItem>(StringComparer.Ordinal)
        {
            [GemSemanticRoles.E40.ProcessJobId] = SecsItem.A(job.ProcessJobId),
            [GemSemanticRoles.E40.ProcessJobState] = SecsItem.U1((byte)job.State),
            [GemSemanticRoles.E40.RecipeId] = SecsItem.A(job.Recipe.RecipeId),
            [GemSemanticRoles.E40.MaterialList] = E40SecsCodec.EncodeMaterialList(job.Materials)
        };
        return _events.TryTriggerSemanticEventAsync(semanticRole, vars, ct);
    }

    private Task NotifyJobEndedAsync(E40ProcessJob job, CancellationToken ct)
        => _jobEndedObserver is not null ? _jobEndedObserver(job, ct) : Task.CompletedTask;
}
