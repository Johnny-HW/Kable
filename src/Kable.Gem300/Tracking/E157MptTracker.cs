namespace Kable.Gem300.Tracking;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem;
using Kable.Gem.Models;
using Kable.Gem300.Abstractions;
using Kable.Hsms.Secs2;

/// <summary>
/// Thread-safe SEMI E157 Module Process Tracking (MPT) tracker managing chamber process states
/// (Idle/Setup/Ready/Executing/Pause/Aborted), recipe/step hooks, and semantic CEIDs/SVIDs.
/// </summary>
public sealed class E157MptTracker
{
    private readonly IGem300EventPublisher _events;
    private readonly TimeProvider _timeProvider;
    private readonly object _sync = new();
    private E157ModuleProcessState _state = E157ModuleProcessState.Idle;
    private E157ModuleProcessState _previousState = E157ModuleProcessState.Idle;
    private string _recipeId = string.Empty;
    private string _stepId = string.Empty;
    private string _stepName = string.Empty;
    private uint _recipeStepNumber;
    private bool _isStepActive;
    private DateTimeOffset _stateEnteredAtUtc;

    public E157MptTracker(IGemEngine? engine = null, string chamberId = "Chamber1", TimeProvider? timeProvider = null)
        : this(engine is not null ? new GemEngineEventPublisher(engine) : NullGem300EventPublisher.Instance, chamberId, timeProvider)
    {
    }

    public E157MptTracker(IGem300EventPublisher? eventPublisher, string chamberId = "Chamber1", TimeProvider? timeProvider = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(chamberId);
        ChamberId = chamberId;
        _events = eventPublisher ?? NullGem300EventPublisher.Instance;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _stateEnteredAtUtc = _timeProvider.GetUtcNow();
    }

    public string ChamberId { get; }
    public E157ModuleProcessState State { get { lock (_sync) return _state; } }
    public E157ModuleProcessState PreviousState { get { lock (_sync) return _previousState; } }
    public string RecipeId { get { lock (_sync) return _recipeId; } }
    public string StepId { get { lock (_sync) return _stepId; } }
    public string StepName { get { lock (_sync) return _stepName; } }
    public uint RecipeStepNumber { get { lock (_sync) return _recipeStepNumber; } }
    public bool IsStepActive { get { lock (_sync) return _isStepActive; } }

    public event EventHandler<E157ModuleStateChangedEventArgs>? StateChanged;

    public E157ModuleProcessSnapshot GetSnapshot()
    {
        lock (_sync)
        {
            return CreateSnapshotLocked();
        }
    }

    public Task<bool> BeginSetupAsync(string recipeId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(recipeId);
        return TryTransitionAsync(E157ModuleProcessState.Setup, recipeId, ct);
    }

    public Task<bool> MarkReadyAsync(CancellationToken ct = default)
        => TryTransitionAsync(E157ModuleProcessState.Ready, null, ct);

    public Task<bool> StartProcessAsync(string? recipeId = null, CancellationToken ct = default)
        => TryTransitionAsync(E157ModuleProcessState.Executing, recipeId, ct);

    public Task<bool> PauseAsync(CancellationToken ct = default)
        => TryTransitionAsync(E157ModuleProcessState.Pause, null, ct);

    public Task<bool> ResumeAsync(CancellationToken ct = default)
        => TryTransitionAsync(E157ModuleProcessState.Executing, null, ct);

    public Task<bool> AbortAsync(CancellationToken ct = default)
        => TryTransitionAsync(E157ModuleProcessState.Aborted, null, ct);

    public Task<bool> ResetToIdleAsync(CancellationToken ct = default)
        => TryTransitionAsync(E157ModuleProcessState.Idle, null, ct);

    public async Task<bool> CompleteProcessAsync(CancellationToken ct = default)
    {
        bool completeActiveStep;
        lock (_sync)
        {
            if (_state != E157ModuleProcessState.Executing)
            {
                return false;
            }

            completeActiveStep = _isStepActive;
        }

        if (completeActiveStep)
        {
            await CompleteStepAsync(ct).ConfigureAwait(false);
        }

        return await TryTransitionAsync(E157ModuleProcessState.Idle, null, ct).ConfigureAwait(false);
    }

    public async Task<bool> StartStepAsync(uint stepNumber, string stepId, string stepName, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stepId);
        ArgumentException.ThrowIfNullOrWhiteSpace(stepName);

        E157ModuleProcessSnapshot snapshot;
        lock (_sync)
        {
            if (_state != E157ModuleProcessState.Executing)
            {
                return false;
            }

            _recipeStepNumber = stepNumber;
            _stepId = stepId;
            _stepName = stepName;
            _isStepActive = true;
            snapshot = CreateSnapshotLocked();
        }

        await _events.TryTriggerSemanticEventAsync(GemSemanticRoles.E157.RecipeStepStarted, BuildVariables(snapshot), ct).ConfigureAwait(false);
        return true;
    }

    public async Task<bool> CompleteStepAsync(CancellationToken ct = default)
    {
        E157ModuleProcessSnapshot snapshot;
        lock (_sync)
        {
            if (_state != E157ModuleProcessState.Executing || !_isStepActive)
            {
                return false;
            }

            _isStepActive = false;
            snapshot = CreateSnapshotLocked();
        }

        await _events.TryTriggerSemanticEventAsync(GemSemanticRoles.E157.RecipeStepCompleted, BuildVariables(snapshot), ct).ConfigureAwait(false);
        return true;
    }

    public async Task<bool> TryTransitionAsync(E157ModuleProcessState targetState, string? recipeId = null, CancellationToken ct = default)
    {
        E157ModuleProcessSnapshot snapshot;
        E157ModuleProcessState previous;
        lock (_sync)
        {
            if (!IsValidTransition(_state, targetState))
            {
                return false;
            }

            previous = _state;
            _previousState = previous;
            _state = targetState;
            _stateEnteredAtUtc = _timeProvider.GetUtcNow();

            if (!string.IsNullOrWhiteSpace(recipeId))
            {
                _recipeId = recipeId;
            }

            if (targetState is E157ModuleProcessState.Idle or E157ModuleProcessState.Aborted)
            {
                _isStepActive = false;
                if (targetState == E157ModuleProcessState.Idle)
                {
                    _recipeId = string.Empty;
                    _stepId = string.Empty;
                    _stepName = string.Empty;
                    _recipeStepNumber = 0;
                }
            }

            snapshot = CreateSnapshotLocked();
        }

        StateChanged?.Invoke(this, new E157ModuleStateChangedEventArgs(snapshot));
        Dictionary<string, SecsItem> vars = BuildVariables(snapshot);
        foreach (KeyValuePair<string, SecsItem> kvp in vars)
        {
            _events.UpdateSemanticVariable(kvp.Key, kvp.Value);
        }

        if (previous == E157ModuleProcessState.Ready && targetState == E157ModuleProcessState.Executing)
        {
            await _events.TryTriggerSemanticEventAsync(GemSemanticRoles.E157.ModuleProcessStarted, vars, ct).ConfigureAwait(false);
        }
        else if (previous == E157ModuleProcessState.Executing && targetState == E157ModuleProcessState.Idle)
        {
            await _events.TryTriggerSemanticEventAsync(GemSemanticRoles.E157.ModuleProcessCompleted, vars, ct).ConfigureAwait(false);
        }

        return true;
    }

    private static bool IsValidTransition(E157ModuleProcessState current, E157ModuleProcessState target)
        => current != target && (current, target) switch
        {
            (E157ModuleProcessState.Idle, E157ModuleProcessState.Setup) => true,
            (E157ModuleProcessState.Setup, E157ModuleProcessState.Ready or E157ModuleProcessState.Idle or E157ModuleProcessState.Aborted) => true,
            (E157ModuleProcessState.Ready, E157ModuleProcessState.Executing or E157ModuleProcessState.Idle or E157ModuleProcessState.Aborted) => true,
            (E157ModuleProcessState.Executing, E157ModuleProcessState.Pause or E157ModuleProcessState.Idle or E157ModuleProcessState.Aborted) => true,
            (E157ModuleProcessState.Pause, E157ModuleProcessState.Executing or E157ModuleProcessState.Aborted) => true,
            (E157ModuleProcessState.Aborted, E157ModuleProcessState.Idle) => true,
            _ => false
        };

    private E157ModuleProcessSnapshot CreateSnapshotLocked()
        => new(ChamberId, _state, _previousState, _recipeId, _stepId, _stepName, _recipeStepNumber, _isStepActive, _stateEnteredAtUtc);

    private static Dictionary<string, SecsItem> BuildVariables(E157ModuleProcessSnapshot snapshot)
        => new(StringComparer.Ordinal)
        {
            [GemSemanticRoles.E157.ChamberId] = SecsItem.A(snapshot.ChamberId),
            [GemSemanticRoles.E157.StepId] = SecsItem.A(snapshot.StepId),
            [GemSemanticRoles.E157.StepName] = SecsItem.A(snapshot.StepName),
            [GemSemanticRoles.E157.RecipeStepNumber] = SecsItem.U4(snapshot.RecipeStepNumber),
            [GemSemanticRoles.E40.RecipeId] = SecsItem.A(snapshot.RecipeId)
        };
}
