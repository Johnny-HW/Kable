namespace Kable.Gem300.E87;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem.Models;
using Kable.Gem300.Abstractions;
using Kable.Hsms.Secs2;

/// <summary>
/// Implements carrier lifecycle commands (Bind, CancelBind, ProceedWithCarrier, CancelCarrier, CarrierRelease).
/// </summary>
internal sealed class E87CarrierOperations
{
    private readonly E87Options _options;
    private readonly E87E39Adapter _e39Adapter;
    private readonly ConcurrentDictionary<byte, E87LoadPortStateMachine> _ports;
    private readonly ConcurrentDictionary<string, E87CarrierStateMachine> _carriers;
    private readonly Func<string, E87LoadPortStateMachine, CancellationToken, Task> _emitPortEvent;
    private readonly Func<string, E87LoadPortStateMachine, E87CarrierStateMachine, CancellationToken, Task> _emitCarrierEvent;
    private readonly object _sync;

    public E87CarrierOperations(
        E87Options options,
        E87E39Adapter e39Adapter,
        ConcurrentDictionary<byte, E87LoadPortStateMachine> ports,
        ConcurrentDictionary<string, E87CarrierStateMachine> carriers,
        Func<string, E87LoadPortStateMachine, CancellationToken, Task> emitPortEvent,
        Func<string, E87LoadPortStateMachine, E87CarrierStateMachine, CancellationToken, Task> emitCarrierEvent,
        object sync)
    {
        _options = options;
        _e39Adapter = e39Adapter;
        _ports = ports;
        _carriers = carriers;
        _emitPortEvent = emitPortEvent;
        _emitCarrierEvent = emitCarrierEvent;
        _sync = sync;
    }

    public E87ActionResult BindCarrier(string carrierId, byte portId, IReadOnlyDictionary<string, SecsItem> parameters)
    {
        if (string.IsNullOrWhiteSpace(carrierId))
        {
            return E87ActionResult.Fail(E87Caack.InvalidDataOrArgument, Gem300ErrorCodes.InsufficientParameters, "Bind requires CARRIERID.");
        }

        if (!_ports.TryGetValue(portId, out E87LoadPortStateMachine? port))
        {
            return E87ActionResult.Fail(E87Caack.InvalidDataOrArgument, Gem300ErrorCodes.InvalidPortId, $"Unknown PortId {portId}.");
        }

        lock (_sync)
        {
            if (!port.IsInService || port.AssociationState == E87AssociationState.Associated)
            {
                return E87ActionResult.Fail(E87Caack.CannotPerformNow, Gem300ErrorCodes.PortInUse, $"LoadPort {portId} cannot bind carrier now.");
            }

            if (_carriers.ContainsKey(carrierId))
            {
                return E87ActionResult.Fail(E87Caack.Rejected, Gem300ErrorCodes.CarrierAlreadyExists, $"Carrier '{carrierId}' already exists.");
            }

            var carrier = new E87CarrierStateMachine(carrierId, portId, _options.DefaultSlotCapacity);
            carrier.SetAttributes(parameters);
            _carriers[carrierId] = carrier;
            port.TryAssociate(carrierId, nameof(BindCarrier));
            _e39Adapter.RegisterCarrier(carrier);
            return E87ActionResult.Ok();
        }
    }

    public E87ActionResult CancelBind(string carrierId, byte portId)
    {
        if (!TryResolvePortAndCarrier(carrierId, portId, out E87LoadPortStateMachine? port, out E87CarrierStateMachine? carrier, out E87ActionResult? err))
        {
            return err!;
        }

        lock (_sync)
        {
            if (carrier!.IsPhysicallyPresent || carrier.AccessingStatus == E87AccessingStatus.InAccess)
            {
                return E87ActionResult.Fail(E87Caack.CannotPerformNow, Gem300ErrorCodes.IncorrectState, "Cannot CancelBind for physically present or in-access carrier.");
            }

            port!.TryDisassociate(nameof(CancelBind));
            _carriers.TryRemove(carrier.CarrierId, out _);
            _e39Adapter.UnregisterCarrier(carrier.CarrierId);
            return E87ActionResult.Ok();
        }
    }

    public async Task<E87ActionResult> ProceedWithCarrierAsync(
        string carrierId,
        byte portId,
        IReadOnlyDictionary<string, SecsItem> parameters,
        Func<string, IReadOnlyList<E87SlotState>, CancellationToken, Task<bool>> onSlotMapRead,
        CancellationToken ct)
    {
        if (!TryResolvePortAndCarrier(carrierId, portId, out E87LoadPortStateMachine? port, out E87CarrierStateMachine? carrier, out E87ActionResult? err))
        {
            return err!;
        }

        if (carrier!.IdStatus == E87CarrierIdStatus.IdVerificationFailed || carrier.SlotMapStatus == E87SlotMapStatus.SlotMapVerificationFailed)
        {
            return E87ActionResult.Fail(E87Caack.Rejected, Gem300ErrorCodes.IncorrectState, "Carrier verification already failed.");
        }

        if (parameters.Count > 0)
        {
            carrier.SetAttributes(parameters);
        }

        bool idNowVerified = false;
        if (carrier.IdStatus == E87CarrierIdStatus.WaitingForHost)
        {
            bool idMatch = string.IsNullOrEmpty(carrierId) || string.Equals(carrier.CarrierId, carrierId, StringComparison.Ordinal);
            carrier.TryCompleteIdVerification(idMatch, nameof(ProceedWithCarrierAsync));
            if (!idMatch)
            {
                return E87ActionResult.Fail(E87Caack.Rejected, Gem300ErrorCodes.CarrierIdVerificationFailed, "CarrierId verification mismatch.");
            }

            idNowVerified = true;
            await _emitCarrierEvent(GemSemanticRoles.E87.CarrierIdVerified, port!, carrier, ct).ConfigureAwait(false);
        }

        if (carrier.SlotMapStatus == E87SlotMapStatus.WaitingForHost)
        {
            List<E87SlotState>? updatedSlotMap = null;
            if (parameters.TryGetValue("SLOTMAP", out SecsItem? slotMapItem) &&
                !E87SecsCodec.TryParseSlotMap(slotMapItem, out updatedSlotMap))
            {
                return E87ActionResult.Fail(E87Caack.InvalidDataOrArgument, Gem300ErrorCodes.InvalidParameterValue, "Invalid SLOTMAP format.");
            }

            if (updatedSlotMap is not null || !idNowVerified || _options.AutoProceedOnIdVerified)
            {
                carrier.TryCompleteSlotMapVerification(verified: true, updatedSlotMap, nameof(ProceedWithCarrierAsync));
                await _emitCarrierEvent(GemSemanticRoles.E87.SlotMapVerified, port!, carrier, ct).ConfigureAwait(false);
            }
        }
        else if (idNowVerified && _options.AutoProceedOnIdVerified && carrier.SlotMapStatus == E87SlotMapStatus.SlotMapNotRead && _options.BypassSlotMapVerification)
        {
            var defaultSlots = new E87SlotState[carrier.Capacity];
            Array.Fill(defaultSlots, E87SlotState.Empty);
            await onSlotMapRead(carrier.CarrierId, defaultSlots, ct).ConfigureAwait(false);
        }

        return E87ActionResult.Ok();
    }

    public Task<E87ActionResult> CancelCarrierAsync(string carrierId, byte portId, CancellationToken ct)
    {
        if (!TryResolvePortAndCarrier(carrierId, portId, out E87LoadPortStateMachine? port, out E87CarrierStateMachine? carrier, out E87ActionResult? err))
        {
            return Task.FromResult(err!);
        }

        return CancelResolvedCarrierAsync(port!, carrier!, ct);
    }

    public Task<E87ActionResult> CancelCarrierAtPortAsync(byte portId, CancellationToken ct)
    {
        if (!_ports.TryGetValue(portId, out E87LoadPortStateMachine? port))
        {
            return Task.FromResult(E87ActionResult.Fail(E87Caack.InvalidDataOrArgument, Gem300ErrorCodes.InvalidPortId, $"Unknown PortId {portId}."));
        }

        string? carrierId = port.AssociatedCarrierId;
        if (string.IsNullOrEmpty(carrierId) || !_carriers.TryGetValue(carrierId, out E87CarrierStateMachine? carrier))
        {
            return Task.FromResult(E87ActionResult.Fail(E87Caack.CannotPerformNow, Gem300ErrorCodes.IncorrectState, $"No carrier associated with Port {portId}."));
        }

        return CancelResolvedCarrierAsync(port, carrier, ct);
    }

    public async Task<E87ActionResult> CarrierReleaseAsync(string carrierId, byte portId, CancellationToken ct)
    {
        if (!TryResolvePortAndCarrier(carrierId, portId, out E87LoadPortStateMachine? port, out E87CarrierStateMachine? carrier, out E87ActionResult? err))
        {
            return err!;
        }

        if (carrier!.AccessingStatus == E87AccessingStatus.InAccess)
        {
            return E87ActionResult.Fail(E87Caack.CannotPerformNow, Gem300ErrorCodes.IncorrectState, "Cannot release carrier while InAccess.");
        }

        if (port!.TrySetTransferState(E87TransferState.ReadyToUnload, nameof(CarrierReleaseAsync)))
        {
            await _emitPortEvent(GemSemanticRoles.E87.LoadPortReadyToUnload, port, ct).ConfigureAwait(false);
        }

        return E87ActionResult.Ok();
    }

    private async Task<E87ActionResult> CancelResolvedCarrierAsync(E87LoadPortStateMachine port, E87CarrierStateMachine carrier, CancellationToken ct)
    {
        if (carrier.AccessingStatus == E87AccessingStatus.InAccess)
        {
            return E87ActionResult.Fail(E87Caack.CannotPerformNow, Gem300ErrorCodes.IncorrectState, "Cannot cancel carrier while InAccess.");
        }

        carrier.TryStopAccess(nameof(CancelResolvedCarrierAsync));
        if (carrier.IdStatus == E87CarrierIdStatus.WaitingForHost)
        {
            carrier.TryCompleteIdVerification(verified: false, nameof(CancelResolvedCarrierAsync));
        }

        if (carrier.SlotMapStatus == E87SlotMapStatus.WaitingForHost)
        {
            carrier.TryCompleteSlotMapVerification(verified: false, reason: nameof(CancelResolvedCarrierAsync));
        }

        if (carrier.IsPhysicallyPresent)
        {
            if (port.TrySetTransferState(E87TransferState.ReadyToUnload, nameof(CancelResolvedCarrierAsync)))
            {
                await _emitPortEvent(GemSemanticRoles.E87.LoadPortReadyToUnload, port, ct).ConfigureAwait(false);
            }
        }
        else
        {
            port.TryDisassociate(nameof(CancelResolvedCarrierAsync));
            _carriers.TryRemove(carrier.CarrierId, out _);
            _e39Adapter.UnregisterCarrier(carrier.CarrierId);
        }

        return E87ActionResult.Ok();
    }

    private bool TryResolvePortAndCarrier(
        string carrierId,
        byte portId,
        out E87LoadPortStateMachine? port,
        out E87CarrierStateMachine? carrier,
        out E87ActionResult? error)
    {
        port = null;
        carrier = null;
        error = null;

        if (!string.IsNullOrEmpty(carrierId))
        {
            if (!_carriers.TryGetValue(carrierId, out carrier))
            {
                error = E87ActionResult.Fail(E87Caack.InvalidDataOrArgument, Gem300ErrorCodes.UnknownObjectInstance, $"Unknown Carrier '{carrierId}'.");
                return false;
            }

            byte effectivePort = portId > 0 ? portId : carrier.PortId;
            if (!_ports.TryGetValue(effectivePort, out port) || carrier.PortId != effectivePort)
            {
                error = E87ActionResult.Fail(E87Caack.InvalidDataOrArgument, Gem300ErrorCodes.InvalidPortId, $"Carrier '{carrierId}' is not at Port {effectivePort}.");
                return false;
            }

            return true;
        }

        if (!_ports.TryGetValue(portId, out port))
        {
            error = E87ActionResult.Fail(E87Caack.InvalidDataOrArgument, Gem300ErrorCodes.InvalidPortId, $"Unknown PortId {portId}.");
            return false;
        }

        string? associatedId = port.AssociatedCarrierId;
        if (string.IsNullOrEmpty(associatedId) || !_carriers.TryGetValue(associatedId, out carrier))
        {
            error = E87ActionResult.Fail(E87Caack.CannotPerformNow, Gem300ErrorCodes.UnknownObjectInstance, $"No carrier at Port {portId}.");
            return false;
        }

        return true;
    }
}
