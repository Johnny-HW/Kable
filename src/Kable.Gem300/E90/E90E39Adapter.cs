namespace Kable.Gem300.E90;

using System;
using Kable.Gem300.E39;
using Kable.Hsms.Secs2;

/// <summary>
/// Projects SEMI E90 Substrate and SubstrateLocation instances into the SEMI E39 Object Services store.
/// </summary>
internal sealed class E90E39Adapter
{
    public const string SubstrateObjectType = "Substrate";
    public const string SubstrateLocationObjectType = "SubstrateLocation";

    private readonly IE39ObjectStore _store;

    public E90E39Adapter(IE39ObjectStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        RegisterObjectTypes();
    }

    public void RegisterLocation(E90SubstrateLocation location)
    {
        ArgumentNullException.ThrowIfNull(location);
        var record = new E39ObjectRecord(SubstrateLocationObjectType, location.LocationId);
        record.SetDynamicAttribute("ObjID", () => SecsItem.A(location.LocationId));
        record.SetDynamicAttribute("SubstLocID", () => SecsItem.A(location.LocationId));
        record.SetDynamicAttribute("LocationType", () => SecsItem.A(location.LocationType));
        record.SetDynamicAttribute("SubstLocState", () => SecsItem.U1((byte)location.State));
        record.SetDynamicAttribute("SubstID", () => SecsItem.A(location.SubstrateId ?? string.Empty));
        _store.Upsert(record);
    }

    public void UnregisterLocation(string locationId)
        => _store.Remove(SubstrateLocationObjectType, locationId);

    public void RegisterSubstrate(E90Substrate substrate)
    {
        ArgumentNullException.ThrowIfNull(substrate);
        var record = new E39ObjectRecord(SubstrateObjectType, substrate.SubstrateId);
        record.SetDynamicAttribute("ObjID", () => SecsItem.A(substrate.SubstrateId));
        record.SetDynamicAttribute("SubstID", () => SecsItem.A(substrate.SubstrateId));
        record.SetDynamicAttribute("SubstLocID", () => SecsItem.A(substrate.CurrentLocationId));
        record.SetDynamicAttribute("SubstTransportState", () => SecsItem.U1((byte)substrate.TransportState));
        record.SetDynamicAttribute("SubstProcessingState", () => SecsItem.U1((byte)substrate.ProcessingState));
        record.SetDynamicAttribute("SubstState", () => SecsItem.U1((byte)substrate.ProcessingState));
        record.SetDynamicAttribute("IDStatus", () => SecsItem.U1((byte)substrate.IdStatus));
        record.SetDynamicAttribute("LotID", () => SecsItem.A(substrate.LotId ?? string.Empty));
        record.SetDynamicAttribute("SourceCarrierID", () => SecsItem.A(substrate.SourceCarrierId ?? string.Empty));
        record.SetDynamicAttribute("SourceSlot", () => SecsItem.U1((byte)Math.Clamp(substrate.SourceSlot ?? 0, 0, byte.MaxValue)));
        record.SetDynamicAttribute("RecipeID", () => SecsItem.A(substrate.RecipeId ?? string.Empty));
        _store.Upsert(record);
    }

    public void UnregisterSubstrate(string substrateId)
        => _store.Remove(SubstrateObjectType, substrateId);

    private void RegisterObjectTypes()
    {
        _store.RegisterObjectType(new E39ObjectTypeDefinition(
            SubstrateLocationObjectType,
            [
                new("ObjID"),
                new("SubstLocID"),
                new("LocationType"),
                new("SubstLocState"),
                new("SubstID")
            ],
            CanHostCreate: false,
            CanHostDelete: false));

        _store.RegisterObjectType(new E39ObjectTypeDefinition(
            SubstrateObjectType,
            [
                new("ObjID"),
                new("SubstID"),
                new("SubstLocID"),
                new("SubstTransportState"),
                new("SubstProcessingState"),
                new("SubstState"),
                new("IDStatus"),
                new("LotID"),
                new("SourceCarrierID"),
                new("SourceSlot"),
                new("RecipeID")
            ],
            CanHostCreate: false,
            CanHostDelete: false));
    }
}
