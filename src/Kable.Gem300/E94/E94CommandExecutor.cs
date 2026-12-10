namespace Kable.Gem300.E94;

using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Models;
using Kable.Gem300.Abstractions;
using Kable.Gem300.E40;

/// <summary>
/// Executes SEMI E94 Control Job lifecycle commands and completion transitions.
/// </summary>
internal sealed class E94CommandExecutor
{
    private readonly E94QueueScheduler _scheduler;
    private readonly E94ResourceCoordinator _resources;
    private readonly ConcurrentDictionary<string, E94ControlJob> _jobs;
    private readonly Func<string, E94ControlJob, CancellationToken, Task> _emitEventAsync;

    public E94CommandExecutor(
        E94QueueScheduler scheduler,
        E94ResourceCoordinator resources,
        ConcurrentDictionary<string, E94ControlJob> jobs,
        Func<string, E94ControlJob, CancellationToken, Task> emitEventAsync)
    {
        _scheduler = scheduler;
        _resources = resources;
        _jobs = jobs;
        _emitEventAsync = emitEventAsync;
    }

    public async Task<E94ActionResult> ExecuteCommandAsync(
        string controlJobId,
        E94ControlJobCommand command,
        CancellationToken ct)
    {
        if (!_jobs.TryGetValue(controlJobId, out E94ControlJob? job))
        {
            return E94ActionResult.Fail(Gem300ErrorCodes.UnknownObjectInstance, $"Unknown ControlJob '{controlJobId}'.");
        }

        return command switch
        {
            E94ControlJobCommand.Hoq => _scheduler.MoveToHeadOfQueue(job),
            E94ControlJobCommand.Deselect => _scheduler.DeselectJob(job),
            E94ControlJobCommand.Start => await StartJobAsync(job, ct).ConfigureAwait(false),
            E94ControlJobCommand.Pause => await PauseJobAsync(job, ct).ConfigureAwait(false),
            E94ControlJobCommand.Resume => await ResumeJobAsync(job, ct).ConfigureAwait(false),
            E94ControlJobCommand.Stop => await TerminateJobAsync(job, isAbort: false, isCancel: false, ct).ConfigureAwait(false),
            E94ControlJobCommand.Abort => await TerminateJobAsync(job, isAbort: true, isCancel: false, ct).ConfigureAwait(false),
            E94ControlJobCommand.Cancel => await TerminateJobAsync(job, isAbort: false, isCancel: true, ct).ConfigureAwait(false),
            _ => E94ActionResult.Fail(Gem300ErrorCodes.CannotPerformNow, $"Unsupported ControlJob command '{command}'.")
        };
    }

    public async Task<bool> CompleteJobAsync(string controlJobId, CancellationToken ct)
    {
        if (!_jobs.TryGetValue(controlJobId, out E94ControlJob? job) ||
            !_scheduler.TryReleaseOnTermination(job, static j => j.StateMachine.TryComplete(nameof(CompleteJobAsync)), out _))
        {
            return false;
        }

        _resources.CompleteCarriers(job);
        await _emitEventAsync(GemSemanticRoles.E94.ControlJobCompleted, job, ct).ConfigureAwait(false);
        _ = await _scheduler.PromoteNextQueuedAsync(ct).ConfigureAwait(false);
        return true;
    }

    private async Task<E94ActionResult> StartJobAsync(E94ControlJob job, CancellationToken ct)
    {
        E94ActionResult beginResult = _scheduler.TryBeginStart(job, out bool newlySelected);
        if (!beginResult.Succeeded)
        {
            return beginResult;
        }

        if (newlySelected)
        {
            await _emitEventAsync(GemSemanticRoles.E94.ControlJobSelected, job, ct).ConfigureAwait(false);
        }

        await _resources.StartLinkedResourcesAsync(job, ct).ConfigureAwait(false);
        await _emitEventAsync(GemSemanticRoles.E94.ControlJobStarted, job, ct).ConfigureAwait(false);
        return E94ActionResult.Ok();
    }

    private async Task<E94ActionResult> PauseJobAsync(E94ControlJob job, CancellationToken ct)
    {
        if (!job.StateMachine.TryPause(nameof(PauseJobAsync)))
        {
            return E94ActionResult.Fail(Gem300ErrorCodes.IncorrectState, $"Cannot pause ControlJob '{job.ControlJobId}' in state '{job.State}'.");
        }

        await _resources.DispatchToProcessJobsAsync(job, E40ProcessJobCommand.Pause, ct).ConfigureAwait(false);
        await _emitEventAsync(GemSemanticRoles.E94.ControlJobPaused, job, ct).ConfigureAwait(false);
        return E94ActionResult.Ok();
    }

    private async Task<E94ActionResult> ResumeJobAsync(E94ControlJob job, CancellationToken ct)
    {
        if (!job.StateMachine.TryResume(nameof(ResumeJobAsync)))
        {
            return E94ActionResult.Fail(Gem300ErrorCodes.IncorrectState, $"Cannot resume ControlJob '{job.ControlJobId}' in state '{job.State}'.");
        }

        await _resources.DispatchToProcessJobsAsync(job, E40ProcessJobCommand.Resume, ct).ConfigureAwait(false);
        await _emitEventAsync(GemSemanticRoles.E94.ControlJobResumed, job, ct).ConfigureAwait(false);
        return E94ActionResult.Ok();
    }

    private async Task<E94ActionResult> TerminateJobAsync(
        E94ControlJob job,
        bool isAbort,
        bool isCancel,
        CancellationToken ct)
    {
        bool released = _scheduler.TryReleaseOnTermination(
            job,
            j => isCancel
                ? j.StateMachine.TryCancel(nameof(TerminateJobAsync))
                : (isAbort ? j.StateMachine.TryAbort(nameof(TerminateJobAsync)) : j.StateMachine.TryStop(nameof(TerminateJobAsync))),
            out bool clearedCurrent);

        if (!released)
        {
            return E94ActionResult.Fail(
                Gem300ErrorCodes.IncorrectState,
                $"Cannot {(isCancel ? "cancel" : isAbort ? "abort" : "stop")} ControlJob '{job.ControlJobId}' in state '{job.State}'.");
        }

        E40ProcessJobCommand pjCommand = isCancel
            ? E40ProcessJobCommand.Cancel
            : (isAbort ? E40ProcessJobCommand.Abort : E40ProcessJobCommand.Stop);
        await _resources.DispatchToProcessJobsAsync(job, pjCommand, ct).ConfigureAwait(false);

        if (!isCancel)
        {
            _resources.StopCarriers(job);
        }

        string semanticRole = isAbort ? GemSemanticRoles.E94.ControlJobAborted : GemSemanticRoles.E94.ControlJobStopped;
        await _emitEventAsync(semanticRole, job, ct).ConfigureAwait(false);

        if (clearedCurrent)
        {
            _ = await _scheduler.PromoteNextQueuedAsync(ct).ConfigureAwait(false);
        }

        return E94ActionResult.Ok();
    }
}
