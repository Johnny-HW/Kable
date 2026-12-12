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
/// Executes load-port state and access mode transitions for <see cref="E87CarrierManager"/>.
/// </summary>
internal sealed class E87PortOperations
{
    private readonly ConcurrentDictionary<byte, E87LoadPortStateMachine> _ports;
    private readonly Func<string, E87LoadPortStateMachine, CancellationToken, Task> _emitPortEvent;
    private readonly Action<string, SecsItem> _updateVariable;

    public E87PortOperations(
        ConcurrentDictionary<byte, E87LoadPortStateMachine> ports,
        Func<string, E87LoadPortStateMachine, CancellationToken, Task> emitPortEvent,
        Action<string, SecsItem> updateVariable)
    {
        _ports = ports;
        _emitPortEvent = emitPortEvent;
        _updateVariable = updateVariable;
    }

    public IReadOnlyList<byte> GetRegisteredPortIds()
    {
        var ids = new List<byte>(_ports.Keys);
        ids.Sort();
        return ids;
    }

    public E87ActionResult ChangeAccess(byte portId, E87AccessMode mode)
    {
        if (!_ports.TryGetValue(portId, out E87LoadPortStateMachine? port))
        {
            return E87ActionResult.Fail(E87Caack.InvalidDataOrArgument, Gem300ErrorCodes.InvalidPortId, $"Unknown PortId {portId}.");
        }

        if (!port.TrySetAccessMode(mode, nameof(ChangeAccess)))
        {
            return E87ActionResult.Fail(E87Caack.CannotPerformNow, Gem300ErrorCodes.IncorrectState, $"Port {portId} is OutOfService.");
        }

        _updateVariable(GemSemanticRoles.E87.AccessMode, SecsItem.U1((byte)mode));
        return E87ActionResult.Ok();
    }

    public E87ActionResult ReserveAtPort(byte portId)
    {
        if (!_ports.TryGetValue(portId, out E87LoadPortStateMachine? port))
        {
            return E87ActionResult.Fail(E87Caack.InvalidDataOrArgument, Gem300ErrorCodes.InvalidPortId, $"Unknown PortId {portId}.");
        }

        return port.TryReserve(nameof(ReserveAtPort))
            ? E87ActionResult.Ok()
            : E87ActionResult.Fail(E87Caack.CannotPerformNow, Gem300ErrorCodes.IncorrectState, $"Port {portId} cannot be reserved.");
    }

    public E87ActionResult CancelReservationAtPort(byte portId)
    {
        if (!_ports.TryGetValue(portId, out E87LoadPortStateMachine? port))
        {
            return E87ActionResult.Fail(E87Caack.InvalidDataOrArgument, Gem300ErrorCodes.InvalidPortId, $"Unknown PortId {portId}.");
        }

        return port.TryCancelReservation(nameof(CancelReservationAtPort))
            ? E87ActionResult.Ok()
            : E87ActionResult.Fail(E87Caack.CannotPerformNow, Gem300ErrorCodes.IncorrectState, $"Port {portId} is not reserved.");
    }

    public async Task<E87ActionResult> SetPortServiceAsync(byte portId, bool inService, CancellationToken ct)
    {
        if (!_ports.TryGetValue(portId, out E87LoadPortStateMachine? port))
        {
            return E87ActionResult.Fail(E87Caack.InvalidDataOrArgument, Gem300ErrorCodes.InvalidPortId, $"Unknown PortId {portId}.");
        }

        bool transitioned = inService
            ? port.TrySetInService(port.AssociationState == E87AssociationState.Associated, nameof(SetPortServiceAsync))
            : port.TrySetOutOfService(nameof(SetPortServiceAsync));

        if (!transitioned)
        {
            return E87ActionResult.Fail(E87Caack.CannotPerformNow, Gem300ErrorCodes.IncorrectState, $"Port {portId} service transition rejected.");
        }

        string ceidRole = inService ? GemSemanticRoles.E87.InService : GemSemanticRoles.E87.OutOfService;
        await _emitPortEvent(ceidRole, port, ct).ConfigureAwait(false);
        return E87ActionResult.Ok();
    }
}
