namespace Kable.Gem300.E87;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using Kable.Gem;
using Kable.Gem.Models;
using Kable.Gem.Routing;
using Kable.Gem300.Abstractions;
using Kable.Gem300.E39;
using Kable.Hsms.Secs2;

/// <summary>
/// SEMI E87 Carrier Management Service (CMS) handling S3F17/S3F18, S3F25/S3F26, E39 projection, and semantic CEIDs.
/// </summary>
public sealed partial class E87CarrierManager
{
    private readonly E87Options _options;
    private readonly IGem300EventPublisher _events;
    private readonly E87E39Adapter _e39Adapter;
    private readonly E87CarrierOperations _operations;
    private readonly E87CommandExecutor _executor;
    private readonly ConcurrentDictionary<byte, E87LoadPortStateMachine> _ports = new();
    private readonly ConcurrentDictionary<string, E87CarrierStateMachine> _carriers = new(StringComparer.Ordinal);
    private readonly object _sync = new();

    public E87CarrierManager(
        E39ObjectServiceManager objectServices,
        IGemEngine? engine = null,
        E87Options? options = null)
        : this(
            (objectServices ?? throw new ArgumentNullException(nameof(objectServices))).Store,
            engine is not null ? new GemEngineEventPublisher(engine) : NullGem300EventPublisher.Instance,
            options)
    {
    }

    public E87CarrierManager(
        IE39ObjectStore objectStore,
        IGem300EventPublisher? eventPublisher = null,
        E87Options? options = null)
    {
        ArgumentNullException.ThrowIfNull(objectStore);
        _options = options ?? new E87Options();
        _events = eventPublisher ?? NullGem300EventPublisher.Instance;
        _e39Adapter = new E87E39Adapter(objectStore);
        _operations = new E87CarrierOperations(
            _options,
            _e39Adapter,
            _ports,
            _carriers,
            EmitPortEventAsync,
            EmitCarrierEventAsync,
            _sync);
        var portOps = new E87PortOperations(_ports, EmitPortEventAsync, _events.UpdateSemanticVariable);
        _executor = new E87CommandExecutor(_operations, portOps);
    }

    public E87Options Options => _options;

    public void RegisterHandlers(GemStreamRouter router)
    {
        ArgumentNullException.ThrowIfNull(router);
        RegisterGeneratedHandlers(router);
    }

    public E87LoadPortStateMachine RegisterLoadPort(
        byte portId,
        string? portName = null,
        E87TransferState initialState = E87TransferState.ReadyToLoad)
    {
        var port = new E87LoadPortStateMachine(portId, portName, initialState);
        if (!_ports.TryAdd(portId, port))
        {
            throw new InvalidOperationException($"LoadPort {portId} is already registered.");
        }

        _e39Adapter.RegisterLoadPort(port);
        return port;
    }

    public bool TryGetLoadPort(byte portId, [NotNullWhen(true)] out E87LoadPortStateMachine? port)
        => _ports.TryGetValue(portId, out port);

    public bool TryGetCarrier(string carrierId, [NotNullWhen(true)] out E87CarrierStateMachine? carrier)
        => _carriers.TryGetValue(carrierId, out carrier);

    public async Task<E87CarrierStateMachine> CarrierArrivedAsync(
        byte portId,
        string carrierId,
        IReadOnlyList<E87SlotState>? initialSlotMap = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(carrierId);
        if (!_ports.TryGetValue(portId, out E87LoadPortStateMachine? port))
        {
            throw new InvalidOperationException($"Unknown LoadPort {portId}.");
        }

        if (!port.IsInService)
        {
            throw new InvalidOperationException($"LoadPort {portId} is OutOfService.");
        }

        E87CarrierStateMachine carrier;
        lock (_sync)
        {
            if (port.AssociationState == E87AssociationState.Associated &&
                !string.Equals(port.AssociatedCarrierId, carrierId, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"LoadPort {portId} is already associated with '{port.AssociatedCarrierId}'.");
            }

            if (!_carriers.TryGetValue(carrierId, out carrier!))
            {
                if (!_options.AutoCreateCarrierOnArrival)
                {
                    throw new InvalidOperationException($"Carrier '{carrierId}' is not bound and auto-create is disabled.");
                }

                carrier = new E87CarrierStateMachine(carrierId, portId, _options.DefaultSlotCapacity);
                _carriers[carrierId] = carrier;
                _e39Adapter.RegisterCarrier(carrier);
            }

            port.TryAssociate(carrierId, nameof(CarrierArrivedAsync));
            port.TrySetTransferState(E87TransferState.TransferBlocked, nameof(CarrierArrivedAsync));
            carrier.MarkArrived();
        }

        await EmitCarrierEventAsync(GemSemanticRoles.E87.CarrierArrived, port, carrier, ct).ConfigureAwait(false);
        await EmitPortEventAsync(GemSemanticRoles.E87.TransferBlocked, port, ct).ConfigureAwait(false);

        if (carrier.TryBeginIdVerification(_options.BypassCarrierIdVerification, nameof(CarrierArrivedAsync)))
        {
            string idEvent = _options.BypassCarrierIdVerification
                ? GemSemanticRoles.E87.CarrierIdVerified
                : GemSemanticRoles.E87.CarrierIdRead;
            await EmitCarrierEventAsync(idEvent, port, carrier, ct).ConfigureAwait(false);
        }

        if (initialSlotMap is not null)
        {
            await OnSlotMapReadAsync(carrierId, initialSlotMap, ct).ConfigureAwait(false);
        }
        else if (_options.AutoProceedOnIdVerified && _options.BypassCarrierIdVerification && _options.BypassSlotMapVerification)
        {
            var defaultSlots = new E87SlotState[carrier.Capacity];
            Array.Fill(defaultSlots, E87SlotState.Empty);
            await OnSlotMapReadAsync(carrierId, defaultSlots, ct).ConfigureAwait(false);
        }

        return carrier;
    }

    public async Task<bool> OnSlotMapReadAsync(string carrierId, IReadOnlyList<E87SlotState> slotMap, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(carrierId);
        ArgumentNullException.ThrowIfNull(slotMap);
        if (!_carriers.TryGetValue(carrierId, out E87CarrierStateMachine? carrier))
        {
            return false;
        }

        if (!carrier.TryBeginSlotMapVerification(slotMap, _options.BypassSlotMapVerification, nameof(OnSlotMapReadAsync)))
        {
            return false;
        }

        if (_options.BypassSlotMapVerification && _ports.TryGetValue(carrier.PortId, out E87LoadPortStateMachine? port))
        {
            await EmitCarrierEventAsync(GemSemanticRoles.E87.SlotMapVerified, port, carrier, ct).ConfigureAwait(false);
        }

        return true;
    }

    public async Task<bool> CarrierRemovedAsync(byte portId, CancellationToken ct = default)
    {
        if (!_ports.TryGetValue(portId, out E87LoadPortStateMachine? port))
        {
            return false;
        }

        E87CarrierStateMachine? removed = null;
        lock (_sync)
        {
            string? carrierId = port.AssociatedCarrierId;
            if (string.IsNullOrEmpty(carrierId))
            {
                return false;
            }

            port.TryDisassociate(nameof(CarrierRemovedAsync));
            port.TrySetTransferState(E87TransferState.ReadyToLoad, nameof(CarrierRemovedAsync));
            if (_carriers.TryRemove(carrierId, out removed))
            {
                _e39Adapter.UnregisterCarrier(carrierId);
            }
        }

        if (removed is not null)
        {
            await EmitCarrierEventAsync(GemSemanticRoles.E87.CarrierRemoved, port, removed, ct).ConfigureAwait(false);
        }

        await EmitPortEventAsync(GemSemanticRoles.E87.LoadPortReadyToLoad, port, ct).ConfigureAwait(false);
        return true;
    }

    [GemHandler(3, 17)]
    private async Task<SecsItem> HandleS3F17Async(SecsItem? body, CancellationToken ct)
    {
        E87CarrierActionRequest req = E87SecsCodec.DecodeS3F17(body);
        E87ActionResult result = await _executor.ExecuteCarrierActionAsync(req, OnSlotMapReadAsync, ct).ConfigureAwait(false);
        return E87SecsCodec.EncodeAck(result);
    }

    [GemHandler(3, 25)]
    private async Task<SecsItem> HandleS3F25Async(SecsItem? body, CancellationToken ct)
    {
        E87PortActionRequest req = E87SecsCodec.DecodeS3F25(body);
        E87ActionResult result = await _executor.ExecutePortActionAsync(req, ct).ConfigureAwait(false);
        return E87SecsCodec.EncodeAck(result);
    }

    [GemHandler(3, 27)]
    private SecsItem HandleS3F27(SecsItem? body)
    {
        E87ChangeAccessRequest req = E87SecsCodec.DecodeS3F27(body);
        E87ChangeAccessResult result = _executor.ExecuteChangeAccess(req);
        return E87SecsCodec.EncodeS3F28(result);
    }

    private Task EmitPortEventAsync(string semanticRole, E87LoadPortStateMachine port, CancellationToken ct)
    {
        var vars = new Dictionary<string, SecsItem>(StringComparer.Ordinal)
        {
            [GemSemanticRoles.E87.PortId] = SecsItem.U1(port.PortId),
            [GemSemanticRoles.E87.TransferState] = SecsItem.U1((byte)port.TransferState),
            [GemSemanticRoles.E87.LoadPortState] = SecsItem.U1((byte)port.TransferState),
            [GemSemanticRoles.E87.AccessMode] = SecsItem.U1((byte)port.AccessMode)
        };
        return _events.TryTriggerSemanticEventAsync(semanticRole, vars, ct);
    }

    private Task EmitCarrierEventAsync(
        string semanticRole,
        E87LoadPortStateMachine port,
        E87CarrierStateMachine carrier,
        CancellationToken ct)
    {
        var vars = new Dictionary<string, SecsItem>(StringComparer.Ordinal)
        {
            [GemSemanticRoles.E87.PortId] = SecsItem.U1(port.PortId),
            [GemSemanticRoles.E87.CarrierId] = SecsItem.A(carrier.CarrierId),
            [GemSemanticRoles.E87.Capacity] = SecsItem.U1((byte)Math.Min(carrier.Capacity, byte.MaxValue)),
            [GemSemanticRoles.E87.CarrierIdStatus] = SecsItem.U1((byte)carrier.IdStatus),
            [GemSemanticRoles.E87.SlotMapStatus] = SecsItem.U1((byte)carrier.SlotMapStatus),
            [GemSemanticRoles.E87.SlotMap] = E87SecsCodec.EncodeSlotMap(carrier.SlotMap)
        };
        return _events.TryTriggerSemanticEventAsync(semanticRole, vars, ct);
    }
}

/// <summary>
/// Port-scoped error entry returned in SEMI E87 S3F28 Change Access replies.
/// </summary>
public sealed record E87PortError(byte PortId, uint Code, string Text);

/// <summary>
/// Result of a SEMI E87 S3F27/S3F28 Change Access command.
/// </summary>
public sealed record E87ChangeAccessResult(E87Caack Caack, IReadOnlyList<E87PortError> Errors)
{
    public bool Succeeded => Caack == E87Caack.Ok && Errors.Count == 0;
}
