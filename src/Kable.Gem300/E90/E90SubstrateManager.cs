namespace Kable.Gem300.E90;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem;
using Kable.Gem.Models;
using Kable.Gem300.Abstractions;
using Kable.Gem300.E39;
using Kable.Hsms.Secs2;

/// <summary>
/// SEMI E90 Substrate Tracking manager coordinating substrate/location registries, transfers, manual recovery, E39 projection, and semantic CEIDs.
/// </summary>
public sealed class E90SubstrateManager
{
    private readonly IGem300EventPublisher _events;
    private readonly E90E39Adapter _e39Adapter;
    private readonly E90SubstrateOperations _operations;
    private readonly ConcurrentDictionary<string, E90SubstrateLocation> _locations = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, E90Substrate> _substrates = new(StringComparer.Ordinal);
    private readonly object _sync = new();

    public E90SubstrateManager(
        E39ObjectServiceManager objectServices,
        IGemEngine? engine = null,
        TimeProvider? timeProvider = null)
        : this(
            (objectServices ?? throw new ArgumentNullException(nameof(objectServices))).Store,
            engine is not null ? new GemEngineEventPublisher(engine) : NullGem300EventPublisher.Instance,
            timeProvider)
    {
    }

    public E90SubstrateManager(
        IE39ObjectStore objectStore,
        IGem300EventPublisher? eventPublisher = null,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(objectStore);
        _events = eventPublisher ?? NullGem300EventPublisher.Instance;
        _e39Adapter = new E90E39Adapter(objectStore);
        _operations = new E90SubstrateOperations(
            _locations,
            _substrates,
            _e39Adapter,
            timeProvider ?? TimeProvider.System,
            _sync);
    }

    public E90SubstrateLocation RegisterLocation(string locationId, string locationType = "Transfer")
    {
        var location = new E90SubstrateLocation(locationId, locationType);
        if (!_locations.TryAdd(locationId, location))
        {
            throw new InvalidOperationException($"SubstrateLocation '{locationId}' is already registered.");
        }

        _e39Adapter.RegisterLocation(location);
        return location;
    }

    public bool TryGetLocation(string locationId, [NotNullWhen(true)] out E90SubstrateLocation? location)
        => _locations.TryGetValue(locationId, out location);

    public bool TryGetSubstrate(string substrateId, [NotNullWhen(true)] out E90Substrate? substrate)
        => _substrates.TryGetValue(substrateId, out substrate);

    public async Task<E90Substrate> CreateSubstrateAsync(
        string substrateId,
        string initialLocationId,
        string? lotId = null,
        string? sourceCarrierId = null,
        int? sourceSlot = null,
        string? destinationLocationId = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(substrateId);
        ArgumentException.ThrowIfNullOrWhiteSpace(initialLocationId);

        E90Substrate substrate = _operations.CreateSubstrate(
            substrateId,
            initialLocationId,
            lotId,
            sourceCarrierId,
            sourceSlot,
            destinationLocationId);

        await EmitSubstrateEventAsync(GemSemanticRoles.E90.SubstrateCreated, substrate, ct).ConfigureAwait(false);
        return substrate;
    }

    public async Task<bool> TransferSubstrateAsync(
        string substrateId,
        string targetLocationId,
        E90SubstrateTransportState? targetTransportState = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(substrateId);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetLocationId);

        if (!_operations.TryTransfer(substrateId, targetLocationId, targetTransportState, out E90Substrate? substrate) ||
            substrate is null)
        {
            return false;
        }

        await EmitSubstrateEventAsync(GemSemanticRoles.E90.SubstrateLocationChanged, substrate, ct).ConfigureAwait(false);
        return true;
    }

    public async Task<bool> StartProcessingAsync(
        string substrateId,
        string? recipeId = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(substrateId);

        if (!_operations.TryStartProcessing(substrateId, recipeId, out E90Substrate? substrate) ||
            substrate is null)
        {
            return false;
        }

        await EmitSubstrateEventAsync(GemSemanticRoles.E90.SubstrateProcessingStarted, substrate, ct).ConfigureAwait(false);
        return true;
    }

    public async Task<bool> CompleteProcessingAsync(
        string substrateId,
        E90SubstrateProcessingState outcome = E90SubstrateProcessingState.Processed,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(substrateId);

        if (!_operations.TryCompleteProcessing(substrateId, outcome, out E90Substrate? substrate) ||
            substrate is null)
        {
            return false;
        }

        await EmitSubstrateEventAsync(GemSemanticRoles.E90.SubstrateProcessingCompleted, substrate, ct).ConfigureAwait(false);
        return true;
    }

    public async Task<bool> RecoverSubstrateAsync(
        string substrateId,
        string? targetLocationId = null,
        E90SubstrateProcessingState recoveredState = E90SubstrateProcessingState.NeedsProcessing,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(substrateId);

        if (!_operations.TryRecover(
                substrateId,
                targetLocationId,
                recoveredState,
                out E90Substrate? substrate,
                out bool locationMoved) ||
            substrate is null)
        {
            return false;
        }

        if (locationMoved)
        {
            await EmitSubstrateEventAsync(GemSemanticRoles.E90.SubstrateLocationChanged, substrate, ct).ConfigureAwait(false);
        }
        else
        {
            UpdateSubstrateVariables(substrate, substrate.CurrentLocationId);
        }

        return true;
    }

    public Task<bool> MarkLostAsync(string substrateId, string? reason = null, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(substrateId);

        if (!_operations.TryMarkLost(substrateId, reason, out E90Substrate? substrate) || substrate is null)
        {
            return Task.FromResult(false);
        }

        UpdateSubstrateVariables(substrate, locationOverride: string.Empty);
        return Task.FromResult(true);
    }

    public Task<bool> SkipSubstrateAsync(string substrateId, string? reason = null, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(substrateId);

        if (!_operations.TrySkip(substrateId, reason, out E90Substrate? substrate) || substrate is null)
        {
            return Task.FromResult(false);
        }

        UpdateSubstrateVariables(substrate, substrate.CurrentLocationId);
        return Task.FromResult(true);
    }

    public async Task<bool> RemoveSubstrateAsync(string substrateId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(substrateId);

        if (!_operations.TryRemove(substrateId, out E90Substrate? removed) || removed is null)
        {
            return false;
        }

        await EmitSubstrateEventAsync(GemSemanticRoles.E90.SubstrateRemoved, removed, ct).ConfigureAwait(false);
        return true;
    }

    private void UpdateSubstrateVariables(E90Substrate substrate, string locationOverride)
    {
        _events.UpdateSemanticVariable(GemSemanticRoles.E90.SubstrateId, SecsItem.A(substrate.SubstrateId));
        _events.UpdateSemanticVariable(GemSemanticRoles.E90.SubstrateLocation, SecsItem.A(locationOverride));
        _events.UpdateSemanticVariable(GemSemanticRoles.E90.SubstrateState, SecsItem.U1((byte)substrate.ProcessingState));
        _events.UpdateSemanticVariable(GemSemanticRoles.E90.LotId, SecsItem.A(substrate.LotId ?? string.Empty));
    }

    private Task EmitSubstrateEventAsync(string semanticRole, E90Substrate substrate, CancellationToken ct)
    {
        var vars = new Dictionary<string, SecsItem>(StringComparer.Ordinal)
        {
            [GemSemanticRoles.E90.SubstrateId] = SecsItem.A(substrate.SubstrateId),
            [GemSemanticRoles.E90.SubstrateLocation] = SecsItem.A(substrate.CurrentLocationId),
            [GemSemanticRoles.E90.SubstrateState] = SecsItem.U1((byte)substrate.ProcessingState),
            [GemSemanticRoles.E90.LotId] = SecsItem.A(substrate.LotId ?? string.Empty)
        };
        return _events.TryTriggerSemanticEventAsync(semanticRole, vars, ct);
    }
}
