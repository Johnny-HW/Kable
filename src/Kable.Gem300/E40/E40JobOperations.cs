namespace Kable.Gem300.E40;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Models;
using Kable.Gem300.Abstractions;
using Kable.Gem300.E87;

/// <summary>
/// Implements atomic SEMI E40 Process Job creation, validation, and dequeue operations.
/// </summary>
internal sealed class E40JobOperations
{
    private readonly E40Options _options;
    private readonly E40E39Adapter _e39Adapter;
    private readonly E87CarrierManager? _carrierManager;
    private readonly ConcurrentDictionary<string, E40ProcessJob> _jobs;
    private readonly Func<string, E40ProcessJob, CancellationToken, Task> _emitEventAsync;
    private readonly object _sync;

    public E40JobOperations(
        E40Options options,
        E40E39Adapter e39Adapter,
        E87CarrierManager? carrierManager,
        ConcurrentDictionary<string, E40ProcessJob> jobs,
        Func<string, E40ProcessJob, CancellationToken, Task> emitEventAsync,
        object sync)
    {
        _options = options;
        _e39Adapter = e39Adapter;
        _carrierManager = carrierManager;
        _jobs = jobs;
        _emitEventAsync = emitEventAsync;
        _sync = sync;
    }

    public async Task<(E40ActionResult Result, E40ProcessJob? Job)> CreateJobAsync(
        E40ProcessJobCreateRequest request,
        TimeProvider timeProvider,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (ValidateRequest(request) is { } validationError)
        {
            return (validationError, null);
        }

        E40ProcessJob job;
        lock (_sync)
        {
            if (_jobs.ContainsKey(request.ProcessJobId))
            {
                return (E40ActionResult.Fail(Gem300ErrorCodes.DuplicateObject, $"ProcessJob '{request.ProcessJobId}' already exists."), null);
            }

            if (_jobs.Count >= Math.Max(1, _options.MaxQueueCapacity))
            {
                return (E40ActionResult.Fail(Gem300ErrorCodes.ResourceNotAvailable, "ProcessJob queue capacity exceeded."), null);
            }

            job = BuildAndRegisterJob(request, timeProvider);
        }

        await _emitEventAsync(GemSemanticRoles.E40.ProcessJobCreated, job, ct).ConfigureAwait(false);
        await AutoStartIfRequestedAsync(job, ct).ConfigureAwait(false);
        return (E40ActionResult.Ok(), job);
    }

    public async Task<(E40ActionResult Result, IReadOnlyList<string> CreatedIds)> MultiCreateJobsAsync(
        IReadOnlyList<E40ProcessJobCreateRequest> requests,
        TimeProvider timeProvider,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(requests);
        if (requests.Count == 0)
        {
            return (E40ActionResult.Fail(Gem300ErrorCodes.InsufficientParameters, "At least one ProcessJob definition is required."), []);
        }

        var batchIds = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < requests.Count; i++)
        {
            if (!batchIds.Add(requests[i].ProcessJobId))
            {
                return (E40ActionResult.Fail(Gem300ErrorCodes.DuplicateObject, $"Duplicate ProcessJob '{requests[i].ProcessJobId}' in batch."), []);
            }

            if (ValidateRequest(requests[i]) is { } validationError)
            {
                return (validationError, []);
            }
        }

        var createdJobs = new List<E40ProcessJob>(requests.Count);
        lock (_sync)
        {
            int capacity = Math.Max(1, _options.MaxQueueCapacity);
            if (_jobs.Count + requests.Count > capacity)
            {
                return (E40ActionResult.Fail(Gem300ErrorCodes.ResourceNotAvailable, "ProcessJob queue capacity exceeded."), []);
            }

            for (int i = 0; i < requests.Count; i++)
            {
                if (_jobs.ContainsKey(requests[i].ProcessJobId))
                {
                    return (E40ActionResult.Fail(Gem300ErrorCodes.DuplicateObject, $"ProcessJob '{requests[i].ProcessJobId}' already exists."), []);
                }
            }

            for (int i = 0; i < requests.Count; i++)
            {
                createdJobs.Add(BuildAndRegisterJob(requests[i], timeProvider));
            }
        }

        var ids = new string[createdJobs.Count];
        for (int i = 0; i < createdJobs.Count; i++)
        {
            E40ProcessJob job = createdJobs[i];
            ids[i] = job.ProcessJobId;
            await _emitEventAsync(GemSemanticRoles.E40.ProcessJobCreated, job, ct).ConfigureAwait(false);
            await AutoStartIfRequestedAsync(job, ct).ConfigureAwait(false);
        }

        return (E40ActionResult.Ok(), ids);
    }

    public Task<(E40ActionResult Result, IReadOnlyList<string> DequeuedIds)> DequeueJobsAsync(
        IReadOnlyList<string> jobIds,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(jobIds);
        if (jobIds.Count == 0)
        {
            return Task.FromResult<(E40ActionResult, IReadOnlyList<string>)>(
                (E40ActionResult.Fail(Gem300ErrorCodes.InsufficientParameters, "At least one PRJOBID is required."), []));
        }

        lock (_sync)
        {
            for (int i = 0; i < jobIds.Count; i++)
            {
                if (!_jobs.TryGetValue(jobIds[i], out E40ProcessJob? job))
                {
                    return Task.FromResult<(E40ActionResult, IReadOnlyList<string>)>(
                        (E40ActionResult.Fail(Gem300ErrorCodes.UnknownObjectInstance, $"Unknown ProcessJob '{jobIds[i]}'."), []));
                }

                if (!job.StateMachine.CanDequeue)
                {
                    return Task.FromResult<(E40ActionResult, IReadOnlyList<string>)>(
                        (E40ActionResult.Fail(Gem300ErrorCodes.CannotPerformNow, $"ProcessJob '{jobIds[i]}' cannot be dequeued in state '{job.State}'."), []));
                }
            }

            for (int i = 0; i < jobIds.Count; i++)
            {
                if (_jobs.TryRemove(jobIds[i], out E40ProcessJob? removed))
                {
                    removed.ClearControlJob();
                    _e39Adapter.UnregisterJob(jobIds[i]);
                }
            }
        }

        return Task.FromResult<(E40ActionResult, IReadOnlyList<string>)>((E40ActionResult.Ok(), [.. jobIds]));
    }

    private async Task AutoStartIfRequestedAsync(E40ProcessJob job, CancellationToken ct)
    {
        if (!job.ProcessStart)
        {
            return;
        }

        _ = job.StateMachine.TryBeginSetup(nameof(AutoStartIfRequestedAsync));
        if (_options.AutoCompleteTransientStates &&
            job.StateMachine.TryCompleteSetup(startImmediately: true, nameof(AutoStartIfRequestedAsync)))
        {
            await _emitEventAsync(GemSemanticRoles.E40.ProcessJobStarted, job, ct).ConfigureAwait(false);
        }
    }

    private E40ProcessJob BuildAndRegisterJob(E40ProcessJobCreateRequest request, TimeProvider timeProvider)
    {
        var job = new E40ProcessJob(
            request.ProcessJobId,
            request.MaterialFormat,
            request.Materials,
            request.Recipe,
            request.ProcessStart,
            request.PauseEvents,
            timeProvider.GetUtcNow());
        _jobs[job.ProcessJobId] = job;
        _e39Adapter.RegisterJob(job);
        return job;
    }

    private E40ActionResult? ValidateRequest(E40ProcessJobCreateRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.ProcessJobId))
        {
            return E40ActionResult.Fail(Gem300ErrorCodes.InsufficientParameters, "PRJOBID cannot be empty.");
        }

        if (request.Materials.Count == 0)
        {
            return E40ActionResult.Fail(Gem300ErrorCodes.InsufficientParameters, "At least one material item is required.");
        }

        if (string.IsNullOrWhiteSpace(request.Recipe.RecipeId))
        {
            return E40ActionResult.Fail(Gem300ErrorCodes.InsufficientParameters, "RecipeId cannot be empty.");
        }

        if (_carrierManager is not null &&
            !_options.AllowAutoCreatedCarriers &&
            request.MaterialFormat == E40MaterialFormat.Carriers)
        {
            for (int i = 0; i < request.Materials.Count; i++)
            {
                E40MaterialSpec mat = request.Materials[i];
                if (!_carrierManager.TryGetCarrier(mat.CarrierId, out E87CarrierStateMachine? carrier))
                {
                    return E40ActionResult.Fail(Gem300ErrorCodes.UnknownObjectInstance, $"Carrier '{mat.CarrierId}' is not registered in E87.");
                }

                if (carrier.IdStatus != E87CarrierIdStatus.IdVerificationOk ||
                    carrier.SlotMapStatus != E87SlotMapStatus.SlotMapVerificationOk)
                {
                    return E40ActionResult.Fail(Gem300ErrorCodes.CannotPerformNow, $"Carrier '{mat.CarrierId}' has not completed ID and SlotMap verification.");
                }

                for (int s = 0; s < mat.Slots.Count; s++)
                {
                    if (mat.Slots[s] == 0 || mat.Slots[s] > carrier.Capacity)
                    {
                        return E40ActionResult.Fail(Gem300ErrorCodes.InvalidParameterValue, $"Slot {mat.Slots[s]} out of range for Carrier '{mat.CarrierId}'.");
                    }
                }
            }
        }

        return null;
    }
}
