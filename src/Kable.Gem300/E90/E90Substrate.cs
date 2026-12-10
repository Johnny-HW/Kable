namespace Kable.Gem300.E90;

using System;
using System.Collections.Generic;
using Kable.Hsms.Secs2;

/// <summary>
/// Thread-safe SEMI E90 Substrate entity combining identity, location, state machine, and transfer history.
/// </summary>
public sealed class E90Substrate
{
    private readonly object _sync = new();
    private readonly List<E90SubstrateHistoryEntry> _history = [];
    private readonly Dictionary<string, SecsItem> _attributes = new(StringComparer.Ordinal);
    private string _currentLocationId;
    private string? _recipeId;

    public E90Substrate(
        string substrateId,
        string initialLocationId,
        string? lotId = null,
        string? sourceCarrierId = null,
        int? sourceSlot = null,
        string? destinationLocationId = null,
        DateTimeOffset? createdAtUtc = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(substrateId);
        ArgumentException.ThrowIfNullOrWhiteSpace(initialLocationId);

        SubstrateId = substrateId;
        SourceLocationId = initialLocationId;
        _currentLocationId = initialLocationId;
        LotId = lotId;
        SourceCarrierId = sourceCarrierId;
        SourceSlot = sourceSlot;
        DestinationLocationId = destinationLocationId;
        StateMachine = new E90SubstrateStateMachine();
        _history.Add(new E90SubstrateHistoryEntry(
            createdAtUtc ?? DateTimeOffset.UtcNow,
            initialLocationId,
            StateMachine.TransportState,
            StateMachine.ProcessingState,
            "Created"));
    }

    public string SubstrateId { get; }
    public string SourceLocationId { get; }
    public string? LotId { get; }
    public string? SourceCarrierId { get; }
    public int? SourceSlot { get; }
    public string? DestinationLocationId { get; }
    public E90SubstrateStateMachine StateMachine { get; }

    public E90SubstrateTransportState TransportState => StateMachine.TransportState;
    public E90SubstrateProcessingState ProcessingState => StateMachine.ProcessingState;
    public E90SubstrateIdStatus IdStatus => StateMachine.IdStatus;

    public string CurrentLocationId
    {
        get { lock (_sync) return _currentLocationId; }
    }

    public string? RecipeId
    {
        get { lock (_sync) return _recipeId; }
    }

    public IReadOnlyList<E90SubstrateHistoryEntry> History
    {
        get { lock (_sync) return [.. _history]; }
    }

    public void SetAttributes(IReadOnlyDictionary<string, SecsItem> attributes)
    {
        ArgumentNullException.ThrowIfNull(attributes);
        lock (_sync)
        {
            foreach (KeyValuePair<string, SecsItem> kvp in attributes)
            {
                _attributes[kvp.Key] = kvp.Value;
            }
        }
    }

    public IReadOnlyDictionary<string, SecsItem> SnapshotAttributes()
    {
        lock (_sync)
        {
            return new Dictionary<string, SecsItem>(_attributes, StringComparer.Ordinal);
        }
    }

    internal void SetRecipe(string? recipeId)
    {
        lock (_sync)
        {
            _recipeId = recipeId;
        }
    }

    internal void RecordLocationAndHistory(string locationId, DateTimeOffset timestampUtc, string? note = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(locationId);
        lock (_sync)
        {
            _currentLocationId = locationId;
            _history.Add(new E90SubstrateHistoryEntry(
                timestampUtc,
                locationId,
                StateMachine.TransportState,
                StateMachine.ProcessingState,
                note));
        }
    }

    internal void RecordHistoryOnly(DateTimeOffset timestampUtc, string? note = null)
    {
        lock (_sync)
        {
            _history.Add(new E90SubstrateHistoryEntry(
                timestampUtc,
                _currentLocationId,
                StateMachine.TransportState,
                StateMachine.ProcessingState,
                note));
        }
    }
}
