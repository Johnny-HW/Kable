namespace Kable.Gem300.E94;

using System;
using System.Collections.Generic;

/// <summary>
/// SEMI E94 Control Job instance orchestrating carrier materials and linked E40 Process Jobs.
/// </summary>
public sealed class E94ControlJob
{
    private readonly object _sync = new();
    private string _currentProcessJobId = string.Empty;

    public E94ControlJob(
        string controlJobId,
        IReadOnlyList<string> carrierInputSpec,
        IReadOnlyList<string> processJobIds,
        E94StartMethod startMethod = E94StartMethod.HostStart,
        string dataCollectionPlan = "",
        IReadOnlyList<string>? materialOutSpec = null,
        IReadOnlyList<string>? pauseEvents = null,
        DateTimeOffset? createdAtUtc = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(controlJobId);
        ArgumentNullException.ThrowIfNull(carrierInputSpec);
        ArgumentNullException.ThrowIfNull(processJobIds);

        ControlJobId = controlJobId;
        CarrierInputSpec = [.. carrierInputSpec];
        ProcessJobIds = [.. processJobIds];
        StartMethod = startMethod;
        DataCollectionPlan = dataCollectionPlan ?? string.Empty;
        MaterialOutSpec = materialOutSpec is not null ? [.. materialOutSpec] : [];
        PauseEvents = pauseEvents is not null ? [.. pauseEvents] : [];
        CreatedAtUtc = createdAtUtc ?? DateTimeOffset.UtcNow;
        StateMachine = new E94ControlJobStateMachine(controlJobId);
    }

    public string ControlJobId { get; }
    public IReadOnlyList<string> CarrierInputSpec { get; }
    public IReadOnlyList<string> MaterialOutSpec { get; }
    public IReadOnlyList<string> ProcessJobIds { get; }
    public E94StartMethod StartMethod { get; }
    public string DataCollectionPlan { get; }
    public IReadOnlyList<string> PauseEvents { get; }
    public DateTimeOffset CreatedAtUtc { get; }
    public E94ControlJobStateMachine StateMachine { get; }
    public E94ControlJobState State => StateMachine.State;
    public E94CompletionOutcome Outcome => StateMachine.Outcome;

    public string CurrentProcessJobId
    {
        get
        {
            lock (_sync)
            {
                return _currentProcessJobId;
            }
        }
    }

    internal void SetCurrentProcessJobId(string? processJobId)
    {
        lock (_sync)
        {
            _currentProcessJobId = processJobId ?? string.Empty;
        }
    }
}
