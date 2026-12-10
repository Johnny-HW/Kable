namespace Kable.Gem300.E90;

using System;

/// <summary>
/// Event payload describing an atomic state transition in an E90 substrate dimension.
/// </summary>
public sealed class E90StateChangedEventArgs<TState> : EventArgs where TState : struct, Enum
{
    public E90StateChangedEventArgs(TState previousState, TState currentState, string? reason = null)
    {
        PreviousState = previousState;
        CurrentState = currentState;
        Reason = reason;
    }

    public TState PreviousState { get; }
    public TState CurrentState { get; }
    public string? Reason { get; }
}

/// <summary>
/// Immutable historical snapshot recorded during a substrate's lifecycle.
/// </summary>
public sealed record E90SubstrateHistoryEntry(
    DateTimeOffset TimestampUtc,
    string LocationId,
    E90SubstrateTransportState TransportState,
    E90SubstrateProcessingState ProcessingState,
    string? Note = null);

/// <summary>
/// Thread-safe SEMI E90 Substrate Location tracking occupancy and current substrate ID.
/// </summary>
public sealed class E90SubstrateLocation
{
    private readonly object _sync = new();
    private E90LocationState _state = E90LocationState.Unoccupied;
    private string? _substrateId;

    public E90SubstrateLocation(string locationId, string locationType = "Transfer")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(locationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(locationType);

        LocationId = locationId;
        LocationType = locationType;
    }

    public string LocationId { get; }
    public string LocationType { get; }

    public E90LocationState State
    {
        get { lock (_sync) return _state; }
    }

    public string? SubstrateId
    {
        get { lock (_sync) return _substrateId; }
    }

    public bool IsOccupied
    {
        get { lock (_sync) return _state == E90LocationState.Occupied; }
    }

    public event EventHandler<E90StateChangedEventArgs<E90LocationState>>? StateChanged;

    public bool TryPlace(string substrateId, string? reason = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(substrateId);

        E90StateChangedEventArgs<E90LocationState>? change = null;
        lock (_sync)
        {
            if (_state == E90LocationState.Occupied)
            {
                return false;
            }

            _state = E90LocationState.Occupied;
            _substrateId = substrateId;
            change = new E90StateChangedEventArgs<E90LocationState>(
                E90LocationState.Unoccupied,
                E90LocationState.Occupied,
                reason ?? nameof(TryPlace));
        }

        StateChanged?.Invoke(this, change);
        return true;
    }

    public bool TryVacate(out string? vacatedSubstrateId, string? reason = null)
    {
        E90StateChangedEventArgs<E90LocationState>? change = null;
        lock (_sync)
        {
            if (_state == E90LocationState.Unoccupied)
            {
                vacatedSubstrateId = null;
                return false;
            }

            vacatedSubstrateId = _substrateId;
            _state = E90LocationState.Unoccupied;
            _substrateId = null;
            change = new E90StateChangedEventArgs<E90LocationState>(
                E90LocationState.Occupied,
                E90LocationState.Unoccupied,
                reason ?? nameof(TryVacate));
        }

        StateChanged?.Invoke(this, change);
        return true;
    }
}
