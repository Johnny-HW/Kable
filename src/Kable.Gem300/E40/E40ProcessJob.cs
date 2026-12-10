namespace Kable.Gem300.E40;

using System;
using System.Collections.Generic;

/// <summary>
/// SEMI E40 Process Job instance binding material specifications, recipe settings, and lifecycle state.
/// </summary>
public sealed class E40ProcessJob
{
    private readonly object _sync = new();
    private string? _controlJobId;

    public E40ProcessJob(
        string processJobId,
        E40MaterialFormat materialFormat,
        IReadOnlyList<E40MaterialSpec> materials,
        E40RecipeSpec recipe,
        bool processStart = false,
        IReadOnlyList<string>? pauseEvents = null,
        DateTimeOffset? createdAtUtc = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(processJobId);
        ArgumentNullException.ThrowIfNull(materials);
        ArgumentNullException.ThrowIfNull(recipe);

        ProcessJobId = processJobId;
        MaterialFormat = materialFormat;
        Materials = [.. materials];
        Recipe = recipe;
        ProcessStart = processStart;
        PauseEvents = pauseEvents is not null ? [.. pauseEvents] : [];
        CreatedAtUtc = createdAtUtc ?? DateTimeOffset.UtcNow;
        StateMachine = new E40ProcessJobStateMachine(processJobId);
    }

    public string ProcessJobId { get; }
    public E40MaterialFormat MaterialFormat { get; }
    public IReadOnlyList<E40MaterialSpec> Materials { get; }
    public E40RecipeSpec Recipe { get; }
    public bool ProcessStart { get; }
    public IReadOnlyList<string> PauseEvents { get; }
    public DateTimeOffset CreatedAtUtc { get; }
    public E40ProcessJobStateMachine StateMachine { get; }
    public E40ProcessJobState State => StateMachine.State;

    public string? ControlJobId
    {
        get
        {
            lock (_sync)
            {
                return _controlJobId;
            }
        }
    }

    public bool TryAssignControlJob(string controlJobId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(controlJobId);
        lock (_sync)
        {
            if (_controlJobId is not null && !string.Equals(_controlJobId, controlJobId, StringComparison.Ordinal))
            {
                return false;
            }

            _controlJobId = controlJobId;
            return true;
        }
    }

    public void ClearControlJob()
    {
        lock (_sync)
        {
            _controlJobId = null;
        }
    }
}
