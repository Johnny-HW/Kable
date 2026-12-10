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
/// Thread-safe SEMI E116 Equipment Performance Tracking (EPT) tracker managing NoState/Idle/Busy/Blocked,
/// blocked reason, task name/type, duration tracking, and semantic CEID/SVID publication.
/// </summary>
public sealed class E116EptTracker
{
    private readonly IGem300EventPublisher _events;
    private readonly TimeProvider _timeProvider;
    private readonly object _sync = new();
    private E116EptState _state = E116EptState.NoState;
    private E116EptState _previousState = E116EptState.NoState;
    private string _blockedReason = string.Empty;
    private string _taskName = string.Empty;
    private E116TaskType _taskType = E116TaskType.None;
    private DateTimeOffset _stateEnteredAtUtc;

    public E116EptTracker(
        IGemEngine? engine = null,
        string moduleId = "Equipment",
        TimeProvider? timeProvider = null)
        : this(
            engine is not null ? new GemEngineEventPublisher(engine) : NullGem300EventPublisher.Instance,
            moduleId,
            timeProvider)
    {
    }

    public E116EptTracker(
        IGem300EventPublisher? eventPublisher,
        string moduleId = "Equipment",
        TimeProvider? timeProvider = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);
        ModuleId = moduleId;
        _events = eventPublisher ?? NullGem300EventPublisher.Instance;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _stateEnteredAtUtc = _timeProvider.GetUtcNow();
    }

    public string ModuleId { get; }

    public E116EptState State
    {
        get { lock (_sync) return _state; }
    }

    public E116EptState PreviousState
    {
        get { lock (_sync) return _previousState; }
    }

    public string BlockedReason
    {
        get { lock (_sync) return _blockedReason; }
    }

    public string TaskName
    {
        get { lock (_sync) return _taskName; }
    }

    public E116TaskType TaskType
    {
        get { lock (_sync) return _taskType; }
    }

    public event EventHandler<E116EptChangedEventArgs>? StateChanged;

    public E116EptSnapshot GetSnapshot()
    {
        lock (_sync)
        {
            return CreateSnapshotLocked();
        }
    }

    public TimeSpan GetTimeInCurrentState()
    {
        lock (_sync)
        {
            TimeSpan elapsed = _timeProvider.GetUtcNow() - _stateEnteredAtUtc;
            return elapsed < TimeSpan.Zero ? TimeSpan.Zero : elapsed;
        }
    }

    public Task<bool> SetIdleAsync(CancellationToken ct = default)
        => TransitionAsync(E116EptState.Idle, taskName: string.Empty, E116TaskType.None, blockedReason: string.Empty, ct);

    public Task<bool> SetBusyAsync(
        string taskName,
        E116TaskType taskType = E116TaskType.Process,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(taskName);
        if (taskType == E116TaskType.None)
        {
            taskType = E116TaskType.Custom;
        }

        return TransitionAsync(E116EptState.Busy, taskName, taskType, blockedReason: string.Empty, ct);
    }

    public Task<bool> SetBlockedAsync(
        string blockedReason,
        string? taskName = null,
        E116TaskType? taskType = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(blockedReason);
        return TransitionAsync(E116EptState.Blocked, taskName, taskType, blockedReason, ct);
    }

    public Task<bool> ResetToNoStateAsync(CancellationToken ct = default)
        => TransitionAsync(E116EptState.NoState, taskName: string.Empty, E116TaskType.None, blockedReason: string.Empty, ct);

    public async Task<bool> TransitionAsync(
        E116EptState targetState,
        string? taskName = null,
        E116TaskType? taskType = null,
        string? blockedReason = null,
        CancellationToken ct = default)
    {
        E116EptSnapshot snapshot;
        bool wasBlocked;
        bool isBlocked;

        lock (_sync)
        {
            string nextTaskName = ResolveTaskNameLocked(targetState, taskName);
            E116TaskType nextTaskType = ResolveTaskTypeLocked(targetState, nextTaskName, taskType);
            string nextReason = targetState == E116EptState.Blocked
                ? (blockedReason ?? string.Empty)
                : string.Empty;

            if (targetState == E116EptState.Blocked && string.IsNullOrWhiteSpace(nextReason))
            {
                throw new ArgumentException("Blocked state requires a non-empty blockedReason.", nameof(blockedReason));
            }

            if (_state == targetState &&
                string.Equals(_taskName, nextTaskName, StringComparison.Ordinal) &&
                _taskType == nextTaskType &&
                string.Equals(_blockedReason, nextReason, StringComparison.Ordinal))
            {
                return false;
            }

            wasBlocked = _state == E116EptState.Blocked;
            isBlocked = targetState == E116EptState.Blocked;

            _previousState = _state;
            _state = targetState;
            _taskName = nextTaskName;
            _taskType = nextTaskType;
            _blockedReason = nextReason;
            _stateEnteredAtUtc = _timeProvider.GetUtcNow();
            snapshot = CreateSnapshotLocked();
        }

        StateChanged?.Invoke(this, new E116EptChangedEventArgs(snapshot));
        Dictionary<string, SecsItem> vars = BuildVariables(snapshot);

        if (wasBlocked && !isBlocked)
        {
            await _events.TryTriggerSemanticEventAsync(GemSemanticRoles.E116.EptUnblocked, vars, ct).ConfigureAwait(false);
        }

        if (!wasBlocked && isBlocked)
        {
            await _events.TryTriggerSemanticEventAsync(GemSemanticRoles.E116.EptBlocked, vars, ct).ConfigureAwait(false);
        }

        await _events.TryTriggerSemanticEventAsync(GemSemanticRoles.E116.EptStateChanged, vars, ct).ConfigureAwait(false);
        return true;
    }

    private string ResolveTaskNameLocked(E116EptState targetState, string? taskName)
    {
        if (targetState is E116EptState.Idle or E116EptState.NoState)
        {
            return string.Empty;
        }

        if (taskName is not null)
        {
            return taskName;
        }

        return _taskName;
    }

    private E116TaskType ResolveTaskTypeLocked(E116EptState targetState, string resolvedTaskName, E116TaskType? taskType)
    {
        if (targetState is E116EptState.Idle or E116EptState.NoState)
        {
            return E116TaskType.None;
        }

        if (taskType.HasValue)
        {
            return taskType.Value;
        }

        return string.IsNullOrEmpty(resolvedTaskName) ? E116TaskType.None : _taskType;
    }

    private E116EptSnapshot CreateSnapshotLocked()
        => new(ModuleId, _state, _previousState, _blockedReason, _taskName, _taskType, _stateEnteredAtUtc);

    private static Dictionary<string, SecsItem> BuildVariables(E116EptSnapshot snapshot)
        => new(StringComparer.Ordinal)
        {
            [GemSemanticRoles.E116.EptState] = SecsItem.U1((byte)snapshot.State),
            [GemSemanticRoles.E116.PreviousEptState] = SecsItem.U1((byte)snapshot.PreviousState),
            [GemSemanticRoles.E116.BlockedReason] = SecsItem.A(snapshot.BlockedReason),
            [GemSemanticRoles.E116.TaskName] = SecsItem.A(snapshot.TaskName)
        };
}
