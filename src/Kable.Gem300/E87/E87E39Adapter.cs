namespace Kable.Gem300.E87;

using System;
using Kable.Gem300.E39;
using Kable.Hsms.Secs2;

/// <summary>
/// Projects SEMI E87 LoadPort and Carrier instances into the SEMI E39 Object Services store with live attributes.
/// </summary>
internal sealed class E87E39Adapter
{
    public const string LoadPortObjectType = "LoadPort";
    public const string CarrierObjectType = "Carrier";

    private readonly IE39ObjectStore _store;

    public E87E39Adapter(IE39ObjectStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        RegisterObjectTypes();
    }

    public void RegisterLoadPort(E87LoadPortStateMachine port)
    {
        ArgumentNullException.ThrowIfNull(port);
        var record = new E39ObjectRecord(LoadPortObjectType, port.PortId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        record.SetDynamicAttribute("ObjID", () => SecsItem.A(record.ObjectId));
        record.SetDynamicAttribute("PortID", () => SecsItem.U1(port.PortId));
        record.SetDynamicAttribute("PortName", () => SecsItem.A(port.PortName));
        record.SetDynamicAttribute("PortTransferState", () => SecsItem.U1((byte)port.TransferState));
        record.SetDynamicAttribute("AccessMode", () => SecsItem.U1((byte)port.AccessMode));
        record.SetDynamicAttribute("ReservationState", () => SecsItem.U1((byte)port.ReservationState));
        record.SetDynamicAttribute("AssociationState", () => SecsItem.U1((byte)port.AssociationState));
        record.SetDynamicAttribute("CarrierID", () => SecsItem.A(port.AssociatedCarrierId ?? string.Empty));
        _store.Upsert(record);
    }

    public void RegisterCarrier(E87CarrierStateMachine carrier)
    {
        ArgumentNullException.ThrowIfNull(carrier);
        var record = new E39ObjectRecord(CarrierObjectType, carrier.CarrierId);
        record.SetDynamicAttribute("ObjID", () => SecsItem.A(carrier.CarrierId));
        record.SetDynamicAttribute("CarrierID", () => SecsItem.A(carrier.CarrierId));
        record.SetDynamicAttribute("PortID", () => SecsItem.U1(carrier.PortId));
        record.SetDynamicAttribute("Capacity", () => SecsItem.U1((byte)Math.Min(carrier.Capacity, byte.MaxValue)));
        record.SetDynamicAttribute("CarrierIDStatus", () => SecsItem.U1((byte)carrier.IdStatus));
        record.SetDynamicAttribute("SlotMapStatus", () => SecsItem.U1((byte)carrier.SlotMapStatus));
        record.SetDynamicAttribute("CarrierAccessingStatus", () => SecsItem.U1((byte)carrier.AccessingStatus));
        record.SetDynamicAttribute("SlotMap", () => E87SecsCodec.EncodeSlotMap(carrier.SlotMap));
        _store.Upsert(record);
    }

    public void UnregisterCarrier(string carrierId)
        => _store.Remove(CarrierObjectType, carrierId);

    private void RegisterObjectTypes()
    {
        _store.RegisterObjectType(new E39ObjectTypeDefinition(
            LoadPortObjectType,
            [
                new("ObjID"),
                new("PortID"),
                new("PortName"),
                new("PortTransferState"),
                new("AccessMode"),
                new("ReservationState"),
                new("AssociationState"),
                new("CarrierID")
            ],
            CanHostCreate: false,
            CanHostDelete: false));

        _store.RegisterObjectType(new E39ObjectTypeDefinition(
            CarrierObjectType,
            [
                new("ObjID"),
                new("CarrierID"),
                new("PortID"),
                new("Capacity"),
                new("CarrierIDStatus"),
                new("SlotMapStatus"),
                new("CarrierAccessingStatus"),
                new("SlotMap")
            ],
            CanHostCreate: false,
            CanHostDelete: false));
    }
}
