namespace Kable.Gem300.E94;

using System;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem300.E40;
using Kable.Gem300.E87;

/// <summary>
/// Coordinates linked SEMI E40 Process Jobs and E87 Carrier access transitions for an E94 Control Job.
/// </summary>
internal sealed class E94ResourceCoordinator
{
    private readonly E94Options _options;
    private readonly E40ProcessJobManager? _processJobs;
    private readonly E87CarrierManager? _carriers;

    public E94ResourceCoordinator(
        E94Options options,
        E40ProcessJobManager? processJobs,
        E87CarrierManager? carriers)
    {
        _options = options;
        _processJobs = processJobs;
        _carriers = carriers;
    }

    public void LinkProcessJobs(E94ControlJob job)
    {
        if (_processJobs is null)
        {
            return;
        }

        for (int i = 0; i < job.ProcessJobIds.Count; i++)
        {
            if (_processJobs.TryGetJob(job.ProcessJobIds[i], out E40ProcessJob? pj))
            {
                _ = pj.TryAssignControlJob(job.ControlJobId);
            }
        }
    }

    public void UnlinkProcessJobs(E94ControlJob job)
    {
        if (_processJobs is null)
        {
            return;
        }

        for (int i = 0; i < job.ProcessJobIds.Count; i++)
        {
            if (_processJobs.TryGetJob(job.ProcessJobIds[i], out E40ProcessJob? pj) &&
                string.Equals(pj.ControlJobId, job.ControlJobId, StringComparison.Ordinal))
            {
                pj.ClearControlJob();
            }
        }
    }

    public async Task StartLinkedResourcesAsync(E94ControlJob job, CancellationToken ct)
    {
        if (_carriers is not null && _options.AutoAccessCarriers)
        {
            for (int i = 0; i < job.CarrierInputSpec.Count; i++)
            {
                if (_carriers.TryGetCarrier(job.CarrierInputSpec[i], out E87CarrierStateMachine? carrier))
                {
                    _ = carrier.TryStartAccess(nameof(StartLinkedResourcesAsync));
                }
            }
        }

        if (_processJobs is not null)
        {
            for (int i = 0; i < job.ProcessJobIds.Count; i++)
            {
                string pjId = job.ProcessJobIds[i];
                if (_processJobs.TryGetJob(pjId, out E40ProcessJob? pj) &&
                    pj.State is E40ProcessJobState.Queued or E40ProcessJobState.SettingUp or E40ProcessJobState.WaitingForStart)
                {
                    job.SetCurrentProcessJobId(pjId);
                    _ = await _processJobs.ExecuteCommandAsync(pjId, E40ProcessJobCommand.Start, ct).ConfigureAwait(false);
                }
            }
        }
    }

    public async Task DispatchToProcessJobsAsync(
        E94ControlJob job,
        E40ProcessJobCommand command,
        CancellationToken ct)
    {
        if (_processJobs is null)
        {
            return;
        }

        for (int i = 0; i < job.ProcessJobIds.Count; i++)
        {
            string pjId = job.ProcessJobIds[i];
            if (_processJobs.TryGetJob(pjId, out E40ProcessJob? pj) && !pj.StateMachine.IsTerminal)
            {
                _ = await _processJobs.ExecuteCommandAsync(pjId, command, ct).ConfigureAwait(false);
            }
        }
    }

    public void CompleteCarriers(E94ControlJob job)
    {
        if (_carriers is null || !_options.AutoAccessCarriers)
        {
            return;
        }

        for (int i = 0; i < job.CarrierInputSpec.Count; i++)
        {
            if (_carriers.TryGetCarrier(job.CarrierInputSpec[i], out E87CarrierStateMachine? carrier))
            {
                _ = carrier.TryCompleteAccess(nameof(CompleteCarriers));
            }
        }
    }

    public void StopCarriers(E94ControlJob job)
    {
        if (_carriers is null || !_options.AutoAccessCarriers)
        {
            return;
        }

        for (int i = 0; i < job.CarrierInputSpec.Count; i++)
        {
            if (_carriers.TryGetCarrier(job.CarrierInputSpec[i], out E87CarrierStateMachine? carrier))
            {
                _ = carrier.TryStopAccess(nameof(StopCarriers));
            }
        }
    }
}
