namespace Kable.Gem300.E40;

using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Models;
using Kable.Gem300.Abstractions;

/// <summary>
/// Executes SEMI E40 Process Job lifecycle commands (Start, Pause, Resume, Stop, Abort, Cancel).
/// </summary>
internal sealed class E40JobCommandExecutor
{
    private readonly E40Options _options;
    private readonly ConcurrentDictionary<string, E40ProcessJob> _jobs;
    private readonly Func<string, E40ProcessJob, CancellationToken, Task> _emitEventAsync;
    private readonly Func<E40ProcessJob, CancellationToken, Task> _onJobEndedAsync;

    public E40JobCommandExecutor(
        E40Options options,
        ConcurrentDictionary<string, E40ProcessJob> jobs,
        Func<string, E40ProcessJob, CancellationToken, Task> emitEventAsync,
        Func<E40ProcessJob, CancellationToken, Task> onJobEndedAsync)
    {
        _options = options;
        _jobs = jobs;
        _emitEventAsync = emitEventAsync;
        _onJobEndedAsync = onJobEndedAsync;
    }

    public async Task<E40ActionResult> ExecuteCommandAsync(
        string processJobId,
        E40ProcessJobCommand command,
        CancellationToken ct)
    {
        if (!_jobs.TryGetValue(processJobId, out E40ProcessJob? job))
        {
            return E40ActionResult.Fail(Gem300ErrorCodes.UnknownObjectInstance, $"Unknown ProcessJob '{processJobId}'.");
        }

        switch (command)
        {
            case E40ProcessJobCommand.Start:
                return await StartJobAsync(job, ct).ConfigureAwait(false);
            case E40ProcessJobCommand.Pause:
                return await PauseJobAsync(job, ct).ConfigureAwait(false);
            case E40ProcessJobCommand.Resume:
                return await ResumeJobAsync(job, ct).ConfigureAwait(false);
            case E40ProcessJobCommand.Stop:
                return await TerminateJobAsync(job, isAbort: false, ct).ConfigureAwait(false);
            case E40ProcessJobCommand.Abort:
                return await TerminateJobAsync(job, isAbort: true, ct).ConfigureAwait(false);
            case E40ProcessJobCommand.Cancel:
                if (!job.StateMachine.TryCancel(nameof(ExecuteCommandAsync)))
                {
                    return E40ActionResult.Fail(Gem300ErrorCodes.IncorrectState, $"Cannot cancel ProcessJob '{processJobId}' in state '{job.State}'.");
                }

                await _emitEventAsync(GemSemanticRoles.E40.ProcessJobStopped, job, ct).ConfigureAwait(false);
                await _onJobEndedAsync(job, ct).ConfigureAwait(false);
                return E40ActionResult.Ok();
            default:
                return E40ActionResult.Fail(Gem300ErrorCodes.InvalidParameterValue, $"Unsupported ProcessJob command '{command}'.");
        }
    }

    private async Task<E40ActionResult> StartJobAsync(E40ProcessJob job, CancellationToken ct)
    {
        E40ProcessJobState state = job.State;
        if (state == E40ProcessJobState.Queued)
        {
            if (!job.StateMachine.TryBeginSetup(nameof(StartJobAsync)))
            {
                return E40ActionResult.Fail(Gem300ErrorCodes.IncorrectState, $"Cannot start ProcessJob '{job.ProcessJobId}'.");
            }

            if (_options.AutoCompleteTransientStates &&
                job.StateMachine.TryCompleteSetup(startImmediately: true, nameof(StartJobAsync)))
            {
                await _emitEventAsync(GemSemanticRoles.E40.ProcessJobStarted, job, ct).ConfigureAwait(false);
            }

            return E40ActionResult.Ok();
        }

        bool started = state == E40ProcessJobState.SettingUp
            ? job.StateMachine.TryCompleteSetup(startImmediately: true, nameof(StartJobAsync))
            : job.StateMachine.TryStart(allowFromSettingUp: false, nameof(StartJobAsync));

        if (!started)
        {
            return E40ActionResult.Fail(Gem300ErrorCodes.IncorrectState, $"Cannot start ProcessJob '{job.ProcessJobId}' in state '{state}'.");
        }

        await _emitEventAsync(GemSemanticRoles.E40.ProcessJobStarted, job, ct).ConfigureAwait(false);
        return E40ActionResult.Ok();
    }

    private async Task<E40ActionResult> PauseJobAsync(E40ProcessJob job, CancellationToken ct)
    {
        if (!job.StateMachine.TryPause(nameof(PauseJobAsync)))
        {
            return E40ActionResult.Fail(Gem300ErrorCodes.IncorrectState, $"Cannot pause ProcessJob '{job.ProcessJobId}' in state '{job.State}'.");
        }

        if (_options.AutoCompleteTransientStates && job.StateMachine.TryCompletePause(nameof(PauseJobAsync)))
        {
            await _emitEventAsync(GemSemanticRoles.E40.ProcessJobPaused, job, ct).ConfigureAwait(false);
        }

        return E40ActionResult.Ok();
    }

    private async Task<E40ActionResult> ResumeJobAsync(E40ProcessJob job, CancellationToken ct)
    {
        if (!job.StateMachine.TryResume(nameof(ResumeJobAsync)))
        {
            return E40ActionResult.Fail(Gem300ErrorCodes.IncorrectState, $"Cannot resume ProcessJob '{job.ProcessJobId}' in state '{job.State}'.");
        }

        await _emitEventAsync(GemSemanticRoles.E40.ProcessJobResumed, job, ct).ConfigureAwait(false);
        return E40ActionResult.Ok();
    }

    private async Task<E40ActionResult> TerminateJobAsync(E40ProcessJob job, bool isAbort, CancellationToken ct)
    {
        bool transitioned = isAbort
            ? job.StateMachine.TryAbort(nameof(TerminateJobAsync))
            : job.StateMachine.TryStop(nameof(TerminateJobAsync));

        if (!transitioned)
        {
            return E40ActionResult.Fail(
                Gem300ErrorCodes.IncorrectState,
                $"Cannot {(isAbort ? "abort" : "stop")} ProcessJob '{job.ProcessJobId}' in state '{job.State}'.");
        }

        if (_options.AutoCompleteTransientStates && job.StateMachine.TryComplete(nameof(TerminateJobAsync)))
        {
            string evt = isAbort ? GemSemanticRoles.E40.ProcessJobAborted : GemSemanticRoles.E40.ProcessJobStopped;
            await _emitEventAsync(evt, job, ct).ConfigureAwait(false);
            await _onJobEndedAsync(job, ct).ConfigureAwait(false);
        }

        return E40ActionResult.Ok();
    }
}
