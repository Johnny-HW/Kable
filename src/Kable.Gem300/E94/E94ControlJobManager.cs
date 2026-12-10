namespace Kable.Gem300.E94;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem;
using Kable.Gem.Models;
using Kable.Gem300.Abstractions;
using Kable.Gem300.E39;
using Kable.Gem300.E40;
using Kable.Gem300.E87;
using Kable.Hsms.Secs2;

/// <summary>
/// SEMI E94 Control Job Management service orchestrating queued/active Control Jobs, E39 hooks, E40 Process Jobs, and E87 carriers.
/// </summary>
public sealed class E94ControlJobManager
{
    private readonly E94Options _options;
    private readonly IGem300EventPublisher _events;
    private readonly E40ProcessJobManager? _processJobs;
    private readonly TimeProvider _timeProvider;
    private readonly E94E39Adapter _e39Adapter;
    private readonly E94QueueScheduler _scheduler;
    private readonly E94CommandExecutor _executor;
    private readonly ConcurrentDictionary<string, E94ControlJob> _jobs = new(StringComparer.Ordinal);
    private readonly List<string> _queue = [];
    private readonly object _sync = new();

    public E94ControlJobManager(
        E39ObjectServiceManager objectServices,
        E40ProcessJobManager? processJobs = null,
        E87CarrierManager? carriers = null,
        IGemEngine? engine = null,
        E94Options? options = null,
        TimeProvider? timeProvider = null)
        : this(
            (objectServices ?? throw new ArgumentNullException(nameof(objectServices))).Store,
            objectServices,
            processJobs,
            carriers,
            engine is not null ? new GemEngineEventPublisher(engine) : NullGem300EventPublisher.Instance,
            options,
            timeProvider)
    {
    }

    public E94ControlJobManager(
        IE39ObjectStore objectStore,
        E40ProcessJobManager? processJobs = null,
        E87CarrierManager? carriers = null,
        IGem300EventPublisher? eventPublisher = null,
        E94Options? options = null,
        TimeProvider? timeProvider = null)
        : this(objectStore, objectServices: null, processJobs, carriers, eventPublisher, options, timeProvider)
    {
    }

    private E94ControlJobManager(
        IE39ObjectStore objectStore,
        E39ObjectServiceManager? objectServices,
        E40ProcessJobManager? processJobs,
        E87CarrierManager? carriers,
        IGem300EventPublisher? eventPublisher,
        E94Options? options,
        TimeProvider? timeProvider)
    {
        ArgumentNullException.ThrowIfNull(objectStore);
        _options = options ?? new E94Options();
        _events = eventPublisher ?? NullGem300EventPublisher.Instance;
        _processJobs = processJobs;
        _timeProvider = timeProvider ?? TimeProvider.System;

        var resources = new E94ResourceCoordinator(_options, processJobs, carriers);
        _scheduler = new E94QueueScheduler(
            _options,
            resources,
            _jobs,
            _queue,
            EmitJobEventAsync,
            UpdateQueueSemanticVariables,
            _sync);
        _executor = new E94CommandExecutor(_scheduler, resources, _jobs, EmitJobEventAsync);
        _e39Adapter = new E94E39Adapter(
            objectStore,
            objectServices,
            CreateFromE39Factory,
            id => _scheduler.TryDeleteLocked(id),
            HandleE39ActionAsync);

        _processJobs?.SetControlJobIntegration(HandleS16F27Async, OnProcessJobEndedAsync);
    }

    public E94Options Options => _options;
    public string? CurrentControlJobId => _scheduler.CurrentControlJobId;

    public bool TryGetControlJob(string controlJobId, [NotNullWhen(true)] out E94ControlJob? controlJob)
    {
        if (string.IsNullOrEmpty(controlJobId))
        {
            controlJob = null;
            return false;
        }

        return _jobs.TryGetValue(controlJobId, out controlJob);
    }

    public IReadOnlyList<string> GetQueuedControlJobIds()
    {
        lock (_sync)
        {
            return [.. _queue];
        }
    }

    public async Task<(E94ActionResult Result, E94ControlJob? Job)> CreateControlJobAsync(
        E94ControlJobCreateRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!_scheduler.TryCreateLocked(request, _timeProvider, out E94ControlJob? job, out E94ActionResult error) || job is null)
        {
            return (error, null);
        }

        _e39Adapter.RegisterJob(job);
        await EmitJobEventAsync(GemSemanticRoles.E94.ControlJobCreated, job, ct).ConfigureAwait(false);
        _ = await _scheduler.PromoteNextQueuedAsync(ct).ConfigureAwait(false);
        return (E94ActionResult.Ok(), job);
    }

    public Task<E94ActionResult> ExecuteCommandAsync(
        string controlJobId,
        E94ControlJobCommand command,
        CancellationToken ct = default)
        => _executor.ExecuteCommandAsync(controlJobId, command, ct);

    public Task<bool> CompleteControlJobAsync(string controlJobId, CancellationToken ct = default)
        => _executor.CompleteJobAsync(controlJobId, ct);

    public bool DeleteControlJob(string controlJobId, out Gem300Error? error)
    {
        error = _scheduler.TryDeleteLocked(controlJobId, _e39Adapter);
        return error is null;
    }

    private E94ControlJob? CreateFromE39Factory(string objectId, IReadOnlyDictionary<string, SecsItem> attrs)
    {
        E94ControlJobCreateRequest request = E94E39Adapter.ParseCreateRequest(objectId, attrs);
        if (!_scheduler.TryCreateLocked(request, _timeProvider, out E94ControlJob? job, out _) || job is null)
        {
            return null;
        }

        ObserveBackgroundTask(EmitJobEventAsync(GemSemanticRoles.E94.ControlJobCreated, job, CancellationToken.None));
        ObserveBackgroundTask(_scheduler.PromoteNextQueuedAsync(CancellationToken.None));
        return job;
    }

    private async Task<E39ActionResult> HandleE39ActionAsync(
        string objectId,
        string command,
        IReadOnlyDictionary<string, SecsItem> parameters,
        CancellationToken ct)
    {
        _ = parameters;
        if (!Enum.TryParse(command.Trim(), ignoreCase: true, out E94ControlJobCommand parsed))
        {
            return E39ActionResult.Fail(Gem300ErrorCodes.CannotPerformNow, $"Unsupported ControlJob action '{command}'.");
        }

        E94ActionResult result = await _executor.ExecuteCommandAsync(objectId, parsed, ct).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            return new E39ActionResult([], result.Errors);
        }

        return _jobs.TryGetValue(objectId, out E94ControlJob? job)
            ? E39ActionResult.Ok(
                new KeyValuePair<string, SecsItem>("ObjID", SecsItem.A(job.ControlJobId)),
                new KeyValuePair<string, SecsItem>("State", SecsItem.U1((byte)job.State)))
            : E39ActionResult.Ok();
    }

    private async Task<(bool Handled, E40ActionResult Result)> HandleS16F27Async(
        E40ControlCommandRequest req,
        CancellationToken ct)
    {
        if (!_jobs.ContainsKey(req.JobId))
        {
            return (false, E40ActionResult.Ok());
        }

        if (!Enum.TryParse(req.Command.Trim(), ignoreCase: true, out E94ControlJobCommand parsed))
        {
            return (true, E40ActionResult.Fail(Gem300ErrorCodes.CannotPerformNow, $"Unsupported ControlJob command '{req.Command}'."));
        }

        E94ActionResult result = await _executor.ExecuteCommandAsync(req.JobId, parsed, ct).ConfigureAwait(false);
        return (true, new E40ActionResult(result.Accepted, result.Errors));
    }

    private async Task OnProcessJobEndedAsync(E40ProcessJob endedJob, CancellationToken ct)
    {
        if (_processJobs is null ||
            string.IsNullOrEmpty(endedJob.ControlJobId) ||
            !_jobs.TryGetValue(endedJob.ControlJobId, out E94ControlJob? cj) ||
            cj.State != E94ControlJobState.Executing)
        {
            return;
        }

        for (int i = 0; i < cj.ProcessJobIds.Count; i++)
        {
            if (_processJobs.TryGetJob(cj.ProcessJobIds[i], out E40ProcessJob? pj) &&
                !pj.StateMachine.IsTerminal)
            {
                return;
            }
        }

        _ = await _executor.CompleteJobAsync(cj.ControlJobId, ct).ConfigureAwait(false);
    }

    private Task EmitJobEventAsync(string semanticRole, E94ControlJob job, CancellationToken ct)
    {
        var vars = new Dictionary<string, SecsItem>(StringComparer.Ordinal)
        {
            [GemSemanticRoles.E94.ControlJobId] = SecsItem.A(job.ControlJobId),
            [GemSemanticRoles.E94.ControlJobState] = SecsItem.U1((byte)job.State),
            [GemSemanticRoles.E94.CurrentControlJob] = SecsItem.A(_scheduler.CurrentControlJobId ?? string.Empty),
            [GemSemanticRoles.E94.QueuedControlJobs] = EncodeQueuedIds()
        };
        return _events.TryTriggerSemanticEventAsync(semanticRole, vars, ct);
    }

    private void UpdateQueueSemanticVariables(E94ControlJob? currentJob)
    {
        _events.UpdateSemanticVariable(GemSemanticRoles.E94.CurrentControlJob, SecsItem.A(currentJob?.ControlJobId ?? string.Empty));
        _events.UpdateSemanticVariable(GemSemanticRoles.E94.QueuedControlJobs, EncodeQueuedIds());
        if (currentJob is not null)
        {
            _events.UpdateSemanticVariable(GemSemanticRoles.E94.ControlJobId, SecsItem.A(currentJob.ControlJobId));
            _events.UpdateSemanticVariable(GemSemanticRoles.E94.ControlJobState, SecsItem.U1((byte)currentJob.State));
        }
    }

    private SecsItem EncodeQueuedIds()
    {
        string[] ids;
        lock (_sync)
        {
            ids = [.. _queue];
        }

        var items = new SecsItem[ids.Length];
        for (int i = 0; i < ids.Length; i++)
        {
            items[i] = SecsItem.A(ids[i]);
        }

        return SecsItem.L(items);
    }

    private static void ObserveBackgroundTask(Task task)
    {
        if (task.IsFaulted)
        {
            _ = task.Exception;
            return;
        }

        if (!task.IsCompleted)
        {
            _ = task.ContinueWith(
                static t => _ = t.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
    }
}
