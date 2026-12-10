namespace Kable.Gem300.E90;

using System;
using System.Collections.Concurrent;

/// <summary>
/// Encapsulates synchronized state transitions and location occupancy mutations for E90 substrates.
/// </summary>
internal sealed class E90SubstrateOperations
{
    private readonly ConcurrentDictionary<string, E90SubstrateLocation> _locations;
    private readonly ConcurrentDictionary<string, E90Substrate> _substrates;
    private readonly E90E39Adapter _e39Adapter;
    private readonly TimeProvider _timeProvider;
    private readonly object _sync;

    public E90SubstrateOperations(
        ConcurrentDictionary<string, E90SubstrateLocation> locations,
        ConcurrentDictionary<string, E90Substrate> substrates,
        E90E39Adapter e39Adapter,
        TimeProvider timeProvider,
        object sync)
    {
        _locations = locations;
        _substrates = substrates;
        _e39Adapter = e39Adapter;
        _timeProvider = timeProvider;
        _sync = sync;
    }

    public E90Substrate CreateSubstrate(
        string substrateId,
        string initialLocationId,
        string? lotId,
        string? sourceCarrierId,
        int? sourceSlot,
        string? destinationLocationId)
    {
        if (!_locations.TryGetValue(initialLocationId, out E90SubstrateLocation? location))
        {
            throw new InvalidOperationException($"Unknown SubstrateLocation '{initialLocationId}'.");
        }

        lock (_sync)
        {
            if (_substrates.ContainsKey(substrateId))
            {
                throw new InvalidOperationException($"Substrate '{substrateId}' already exists.");
            }

            if (!location.TryPlace(substrateId, nameof(CreateSubstrate)))
            {
                throw new InvalidOperationException($"SubstrateLocation '{initialLocationId}' is already occupied.");
            }

            var substrate = new E90Substrate(
                substrateId,
                initialLocationId,
                lotId,
                sourceCarrierId,
                sourceSlot,
                destinationLocationId,
                _timeProvider.GetUtcNow());

            _substrates[substrateId] = substrate;
            _e39Adapter.RegisterSubstrate(substrate);
            return substrate;
        }
    }

    public bool TryTransfer(
        string substrateId,
        string targetLocationId,
        E90SubstrateTransportState? targetTransportState,
        out E90Substrate? substrate)
    {
        substrate = null;
        if (!_substrates.TryGetValue(substrateId, out E90Substrate? found) ||
            !_locations.TryGetValue(targetLocationId, out E90SubstrateLocation? targetLocation))
        {
            return false;
        }

        lock (_sync)
        {
            if (found.ProcessingState == E90SubstrateProcessingState.Lost ||
                targetLocation.IsOccupied ||
                string.Equals(found.CurrentLocationId, targetLocationId, StringComparison.Ordinal))
            {
                return false;
            }

            if (_locations.TryGetValue(found.CurrentLocationId, out E90SubstrateLocation? previousLocation))
            {
                previousLocation.TryVacate(out _, nameof(TryTransfer));
            }

            if (!targetLocation.TryPlace(substrateId, nameof(TryTransfer)))
            {
                return false;
            }

            E90SubstrateTransportState resolved = targetTransportState ?? ResolveTransportState(found, targetLocation);
            if (found.TransportState != resolved)
            {
                found.StateMachine.TrySetTransportState(resolved, nameof(TryTransfer));
            }

            found.RecordLocationAndHistory(targetLocationId, _timeProvider.GetUtcNow(), "Transferred");
            substrate = found;
            return true;
        }
    }

    public bool TryStartProcessing(string substrateId, string? recipeId, out E90Substrate? substrate)
        => TryMutate(
            substrateId,
            found =>
            {
                if (!found.StateMachine.TryStartProcessing(nameof(TryStartProcessing)))
                {
                    return false;
                }

                if (!string.IsNullOrWhiteSpace(recipeId))
                {
                    found.SetRecipe(recipeId);
                }

                return true;
            },
            "ProcessingStarted",
            out substrate);

    public bool TryCompleteProcessing(
        string substrateId,
        E90SubstrateProcessingState outcome,
        out E90Substrate? substrate)
        => TryMutate(
            substrateId,
            found => found.StateMachine.TryCompleteProcessing(outcome, nameof(TryCompleteProcessing)),
            $"ProcessingCompleted:{outcome}",
            out substrate);

    public bool TryRecover(
        string substrateId,
        string? targetLocationId,
        E90SubstrateProcessingState recoveredState,
        out E90Substrate? substrate,
        out bool locationMoved)
    {
        substrate = null;
        locationMoved = false;
        if (!_substrates.TryGetValue(substrateId, out E90Substrate? found))
        {
            return false;
        }

        lock (_sync)
        {
            E90SubstrateLocation? targetLocation = null;
            if (!string.IsNullOrWhiteSpace(targetLocationId) &&
                (!_locations.TryGetValue(targetLocationId, out targetLocation) || targetLocation.IsOccupied))
            {
                return false;
            }

            if (!found.StateMachine.TryRecover(recoveredState, nameof(TryRecover)))
            {
                return false;
            }

            if (targetLocation is not null)
            {
                if (_locations.TryGetValue(found.CurrentLocationId, out E90SubstrateLocation? previousLocation))
                {
                    previousLocation.TryVacate(out _, nameof(TryRecover));
                }

                targetLocation.TryPlace(substrateId, nameof(TryRecover));
                found.StateMachine.TrySetTransportState(ResolveTransportState(found, targetLocation), nameof(TryRecover));
                found.RecordLocationAndHistory(targetLocation.LocationId, _timeProvider.GetUtcNow(), "Recovered");
                locationMoved = true;
            }
            else
            {
                found.RecordHistoryOnly(_timeProvider.GetUtcNow(), $"Recovered:{recoveredState}");
            }

            substrate = found;
            return true;
        }
    }

    public bool TryMarkLost(string substrateId, string? reason, out E90Substrate? substrate)
        => TryMutate(
            substrateId,
            found =>
            {
                if (!found.StateMachine.TryMarkLost(reason ?? nameof(TryMarkLost)))
                {
                    return false;
                }

                if (_locations.TryGetValue(found.CurrentLocationId, out E90SubstrateLocation? currentLocation))
                {
                    currentLocation.TryVacate(out _, nameof(TryMarkLost));
                }

                return true;
            },
            reason ?? "Lost",
            out substrate);

    public bool TrySkip(string substrateId, string? reason, out E90Substrate? substrate)
        => TryMutate(
            substrateId,
            found => found.StateMachine.TrySkip(reason ?? nameof(TrySkip)),
            reason ?? "Skipped",
            out substrate);

    public bool TryRemove(string substrateId, out E90Substrate? removed)
    {
        lock (_sync)
        {
            if (!_substrates.TryRemove(substrateId, out removed))
            {
                return false;
            }

            if (_locations.TryGetValue(removed.CurrentLocationId, out E90SubstrateLocation? location) &&
                string.Equals(location.SubstrateId, substrateId, StringComparison.Ordinal))
            {
                location.TryVacate(out _, nameof(TryRemove));
            }

            _e39Adapter.UnregisterSubstrate(substrateId);
            return true;
        }
    }

    private bool TryMutate(
        string substrateId,
        Func<E90Substrate, bool> transition,
        string historyNote,
        out E90Substrate? substrate)
    {
        substrate = null;
        if (!_substrates.TryGetValue(substrateId, out E90Substrate? found))
        {
            return false;
        }

        lock (_sync)
        {
            if (!transition(found))
            {
                return false;
            }

            found.RecordHistoryOnly(_timeProvider.GetUtcNow(), historyNote);
            substrate = found;
            return true;
        }
    }

    private static E90SubstrateTransportState ResolveTransportState(
        E90Substrate substrate,
        E90SubstrateLocation targetLocation)
    {
        if (string.Equals(targetLocation.LocationId, substrate.SourceLocationId, StringComparison.Ordinal))
        {
            return E90SubstrateTransportState.AtSource;
        }

        if ((!string.IsNullOrEmpty(substrate.DestinationLocationId) &&
             string.Equals(targetLocation.LocationId, substrate.DestinationLocationId, StringComparison.Ordinal)) ||
            string.Equals(targetLocation.LocationType, "Destination", StringComparison.OrdinalIgnoreCase))
        {
            return E90SubstrateTransportState.AtDestination;
        }

        return E90SubstrateTransportState.AtWork;
    }
}
