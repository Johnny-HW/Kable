namespace Kable.Gem300.E94;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Models;
using Kable.Gem300.Abstractions;

/// <summary>
/// Manages the SEMI E94 Control Job queue, active selection slot, HOQ ordering, and deletion.
/// </summary>
internal sealed class E94QueueScheduler
{
    private readonly E94Options _options;
    private readonly E94ResourceCoordinator _resources;
    private readonly ConcurrentDictionary<string, E94ControlJob> _jobs;
    private readonly List<string> _queue;
    private readonly Func<string, E94ControlJob, CancellationToken, Task> _emitEventAsync;
    private readonly Action<E94ControlJob?> _updateQueueVariables;
    private readonly object _sync;
    private string? _currentControlJobId;

    public E94QueueScheduler(
        E94Options options,
        E94ResourceCoordinator resources,
        ConcurrentDictionary<string, E94ControlJob> jobs,
        List<string> queue,
        Func<string, E94ControlJob, CancellationToken, Task> emitEventAsync,
        Action<E94ControlJob?> updateQueueVariables,
        object sync)
    {
        _options = options;
        _resources = resources;
        _jobs = jobs;
        _queue = queue;
        _emitEventAsync = emitEventAsync;
        _updateQueueVariables = updateQueueVariables;
        _sync = sync;
    }

    public string? CurrentControlJobId
    {
        get
        {
            lock (_sync)
            {
                return _currentControlJobId;
            }
        }
    }

    public bool TryCreateLocked(
        E94ControlJobCreateRequest request,
        TimeProvider timeProvider,
        out E94ControlJob? job,
        out E94ActionResult error)
    {
        job = null;
        if (string.IsNullOrWhiteSpace(request.ControlJobId))
        {
            error = E94ActionResult.Fail(Gem300ErrorCodes.InsufficientParameters, "ControlJobId cannot be empty.");
            return false;
        }

        lock (_sync)
        {
            if (_jobs.ContainsKey(request.ControlJobId))
            {
                error = E94ActionResult.Fail(Gem300ErrorCodes.DuplicateObject, $"ControlJob '{request.ControlJobId}' already exists.");
                return false;
            }

            if (_jobs.Count >= Math.Max(1, _options.MaxQueueCapacity))
            {
                error = E94ActionResult.Fail(Gem300ErrorCodes.ResourceNotAvailable, "ControlJob queue capacity exceeded.");
                return false;
            }

            job = new E94ControlJob(
                request.ControlJobId,
                request.CarrierInputSpec,
                request.ProcessJobIds,
                request.StartMethod,
                request.DataCollectionPlan,
                request.MaterialOutSpec,
                request.PauseEvents,
                timeProvider.GetUtcNow());

            _jobs[job.ControlJobId] = job;
            _queue.Add(job.ControlJobId);
            _resources.LinkProcessJobs(job);
            _updateQueueVariables(GetCurrentJobLocked());
        }

        error = E94ActionResult.Ok();
        return true;
    }

    public async Task<E94ActionResult> PromoteNextQueuedAsync(CancellationToken ct)
    {
        E94ControlJob? promoted = null;
        bool autoStarted = false;

        lock (_sync)
        {
            if (_currentControlJobId is not null || _queue.Count == 0)
            {
                _updateQueueVariables(GetCurrentJobLocked());
                return E94ActionResult.Ok();
            }

            string nextId = _queue[0];
            if (!_jobs.TryGetValue(nextId, out E94ControlJob? candidate))
            {
                _queue.RemoveAt(0);
                _updateQueueVariables(null);
                return E94ActionResult.Ok();
            }

            if (candidate.StartMethod == E94StartMethod.AutoStart || _options.AutoSelectOnQueued)
            {
                _queue.RemoveAt(0);
                _currentControlJobId = candidate.ControlJobId;
                _ = candidate.StateMachine.TrySelect(nameof(PromoteNextQueuedAsync));
                _ = candidate.StateMachine.TryMarkWaitingForStart(nameof(PromoteNextQueuedAsync));
                if (candidate.StartMethod == E94StartMethod.AutoStart)
                {
                    _ = candidate.StateMachine.TryStart(allowFromSelected: true, nameof(PromoteNextQueuedAsync));
                    autoStarted = true;
                }

                promoted = candidate;
            }

            _updateQueueVariables(GetCurrentJobLocked());
        }

        if (promoted is not null)
        {
            await _emitEventAsync(GemSemanticRoles.E94.ControlJobSelected, promoted, ct).ConfigureAwait(false);
            if (autoStarted)
            {
                await _resources.StartLinkedResourcesAsync(promoted, ct).ConfigureAwait(false);
                await _emitEventAsync(GemSemanticRoles.E94.ControlJobStarted, promoted, ct).ConfigureAwait(false);
            }
        }

        return E94ActionResult.Ok();
    }

    public E94ActionResult MoveToHeadOfQueue(E94ControlJob job)
    {
        lock (_sync)
        {
            if (job.State != E94ControlJobState.Queued)
            {
                return E94ActionResult.Fail(Gem300ErrorCodes.IncorrectState, $"HOQ requires ControlJob '{job.ControlJobId}' to be Queued.");
            }

            _queue.Remove(job.ControlJobId);
            _queue.Insert(0, job.ControlJobId);
            _updateQueueVariables(GetCurrentJobLocked());
            return E94ActionResult.Ok();
        }
    }

    public E94ActionResult DeselectJob(E94ControlJob job)
    {
        lock (_sync)
        {
            if (!job.StateMachine.TryDeselect(nameof(DeselectJob)))
            {
                return E94ActionResult.Fail(Gem300ErrorCodes.IncorrectState, $"Cannot deselect ControlJob '{job.ControlJobId}' in state '{job.State}'.");
            }

            if (string.Equals(_currentControlJobId, job.ControlJobId, StringComparison.Ordinal))
            {
                _currentControlJobId = null;
            }

            _queue.Remove(job.ControlJobId);
            _queue.Add(job.ControlJobId);
            _updateQueueVariables(null);
            return E94ActionResult.Ok();
        }
    }

    public E94ActionResult TryBeginStart(E94ControlJob job, out bool newlySelected)
    {
        newlySelected = false;
        lock (_sync)
        {
            if (_currentControlJobId is not null &&
                !string.Equals(_currentControlJobId, job.ControlJobId, StringComparison.Ordinal))
            {
                return E94ActionResult.Fail(Gem300ErrorCodes.CannotPerformNow, $"ControlJob '{_currentControlJobId}' is currently active.");
            }

            if (job.State == E94ControlJobState.Queued)
            {
                _queue.Remove(job.ControlJobId);
                _ = job.StateMachine.TrySelect(nameof(TryBeginStart));
                _ = job.StateMachine.TryMarkWaitingForStart(nameof(TryBeginStart));
                newlySelected = true;
            }

            if (!job.StateMachine.TryStart(allowFromSelected: true, nameof(TryBeginStart)))
            {
                return E94ActionResult.Fail(Gem300ErrorCodes.IncorrectState, $"Cannot start ControlJob '{job.ControlJobId}' in state '{job.State}'.");
            }

            _currentControlJobId = job.ControlJobId;
            _updateQueueVariables(job);
            return E94ActionResult.Ok();
        }
    }

    public bool TryReleaseOnTermination(
        E94ControlJob job,
        Func<E94ControlJob, bool> transition,
        out bool clearedCurrent)
    {
        clearedCurrent = false;
        lock (_sync)
        {
            if (!transition(job))
            {
                return false;
            }

            _queue.Remove(job.ControlJobId);
            if (string.Equals(_currentControlJobId, job.ControlJobId, StringComparison.Ordinal))
            {
                _currentControlJobId = null;
                clearedCurrent = true;
            }

            job.SetCurrentProcessJobId(null);
            _updateQueueVariables(GetCurrentJobLocked());
            return true;
        }
    }

    public Gem300Error? TryDeleteLocked(string controlJobId, E94E39Adapter? adapter = null)
    {
        lock (_sync)
        {
            if (!_jobs.TryGetValue(controlJobId, out E94ControlJob? job))
            {
                return new Gem300Error(Gem300ErrorCodes.UnknownObjectInstance, $"Unknown ControlJob '{controlJobId}'.");
            }

            if (!job.StateMachine.CanDelete)
            {
                return new Gem300Error(
                    Gem300ErrorCodes.CannotPerformNow,
                    $"ControlJob '{controlJobId}' cannot be deleted in state '{job.State}'.");
            }

            _jobs.TryRemove(controlJobId, out _);
            _queue.Remove(controlJobId);
            if (string.Equals(_currentControlJobId, controlJobId, StringComparison.Ordinal))
            {
                _currentControlJobId = null;
            }

            _resources.UnlinkProcessJobs(job);
            _updateQueueVariables(GetCurrentJobLocked());
        }

        adapter?.UnregisterJob(controlJobId);
        return null;
    }

    private E94ControlJob? GetCurrentJobLocked()
        => _currentControlJobId is not null && _jobs.TryGetValue(_currentControlJobId, out E94ControlJob? cj)
            ? cj
            : null;
}
